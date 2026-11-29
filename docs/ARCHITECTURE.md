# Arquitetura do FocusGuard

## Camadas (dependências apontam para dentro)

```text
Worker (serviço) ──► Infrastructure (Windows, SQLite, log, pipes) ──► Application ──► Domain
Desktop (WPF)    ──► Infrastructure (cliente do pipe, atalhos, processos) ──► Application (contrato)
NativeHost       ──► Infrastructure (verificação do servidor) ──► Application (contrato web)
```

| Projeto | Responsabilidade | Depende de |
|---|---|---|
| `FocusGuard.Domain` (`net9.0`) | Regras puras: `ExecutablePath`, `ApplicationRule(Set)`, `ProtectedExecutables`, `Profile`, `Schedule` (rotina semanal, ocorrências em UTC), `FocusSession` (snapshot), `UnlockPolicy`/`UnlockLevel`, `PasswordHash` (PBKDF2). Sem WPF, SQLite ou APIs do Windows. | — |
| `FocusGuard.Application` (`net9.0`) | `BlockingEngine` (várias sessões), `FocusService` (sessões e desbloqueio), `ProfileService` (perfis/regras), `ScheduleService` (rotinas), `ScheduleRunner` (inicia sessões de rotina), `RuleRegistrationService`; portas `IProcessMonitor`, `IProcessController`, `IExecutableResolver`, `IProfileRepository`, `ISessionRepository`, `IScheduleRepository`. | Domain, Logging.Abstractions |
| `FocusGuard.Infrastructure` (`net9.0-windows`) | `WmiProcessMonitor`, `WindowsProcessController` (Win32), `WindowsExecutableResolver` (COM ShellLink), `SqliteDatabase` + repositórios, `FileLoggerProvider`, `FocusGuardPaths`; `AddFocusGuardEngine()` para DI. | Application, System.Management, Microsoft.Data.Sqlite |
| `FocusGuard.Worker` (`net9.0-windows`, serviço/console) | Hospeda o motor: banco, restauração, rotinas, pipes do painel e do NativeHost (`EngineService`). | Infrastructure, Hosting.WindowsServices |
| `FocusGuard.NativeHost` (`net9.0-windows`, console) | Host de Native Messaging: stdin/stdout ↔ Named Pipe, valida mensagens e confere o servidor. | Infrastructure |
| `extension/` (TypeScript, MV3) | Extensão do Brave: DNR, página de bloqueio, SPA/abas abertas, popup. | — (contrato JSON) |
| `FocusGuard.Desktop` (`net9.0-windows`, WPF) | Painel: cliente do motor (`ControlClient`), view models (CommunityToolkit.Mvvm), diálogos, bandeja (Hardcodet.NotifyIcon.Wpf), instância única. | Infrastructure |

O motor (`BlockingEngine` + `FocusService` + `ProfileService` + `ScheduleService`/`ScheduleRunner`) não conhece a UI. Até a Etapa 3 rodava
no processo desktop; desde a Etapa 4 a composição (`AddFocusGuardEngine`) é hospedada no Worker
(Windows Service) e o painel fala com ele via Named Pipes (`AddFocusGuardClient`).

## Fluxo de bloqueio

1. `FocusService.StartTimerSession(perfil, duração)` cria `FocusSession` com **snapshot** do perfil
   (regras + política de desbloqueio, instantes UTC), **persiste** a sessão e chama
   `BlockingEngine.Start`.
2. O motor mantém um dicionário de sessões ativas e bloqueia a **união** das regras:
   - inicia o `IProcessMonitor` na primeira sessão e o para quando a última termina;
   - cada sessão tem seu timer de expiração; há um único timer de reconciliação;
   - faz uma varredura imediata para encerrar programas **já abertos**.
3. Para cada processo novo (evento) ou encontrado na varredura:
   - regras vigentes = sessões não expiradas pelo relógio de parede;
   - pré-filtro barato pelo nome do arquivo (`IsCandidateName`);
   - obtém o caminho completo (do evento ou `QueryFullProcessImageName`);
   - sem caminho confiável → **ignora** (nunca encerra processo não identificado);
   - caminho idêntico a uma regra → `IProcessController.TryTerminate(pid, caminhoEsperado)`.
4. `WindowsProcessController.TryTerminate` abre **um** handle, confirma o caminho **nesse handle**
   e só então chama `TerminateProcess`. Um PID reutilizado por outro programa nunca é encerrado.
5. Na expiração de uma sessão, só as regras dela deixam de valer; programas exigidos por outra
   sessão ativa continuam bloqueados. O fim é gravado no SQLite (`ended_at_utc`, `end_reason`).

### Fontes de eventos e fallback

| Fonte | Requer | Latência | Uso |
|---|---|---|---|
| `Win32_ProcessStartTrace` | Administrador | ~imediata | Tentada primeiro; será a normal no Worker (LocalSystem). |
| `__InstanceCreationEvent WITHIN 1` | Nada | até ~1 s | Usada no protótipo sem elevação. |
| Varredura periódica (`Process.GetProcesses`) | Nada | 3 s | Fallback se o WMI falhar ao iniciar ou cair durante a sessão. |

Mesmo com WMI funcionando, há reconciliação a cada 30 s. Não há `Thread.Sleep` nem polling de alta
frequência no motor.

## Sessões persistentes e relógio

- Início/fim gravados em UTC (ms Unix). Ao abrir o app, `FocusService.RestoreSessions()`:
  - sessão já expirada → marcada como `Expired`, não é retomada;
  - sessão vigente → volta ao motor com o **mesmo fim** (a duração nunca reinicia).
- Fechar o app (`BlockingEngine.Dispose`) **não** marca sessões como encerradas.
- Relógio atrasado para antes do início: o fim é limitado a `agora + duração` (atrasar o relógio
  nunca prolonga a sessão além do escolhido).
- Relógio adiantado/suspensão: o timer de expiração é monotônico, mas os handlers e a
  reconciliação (30 s) verificam o relógio de parede; se a sessão já passou do fim, ela termina.
  Alterar o relógio do Windows exige privilégio de administrador, que de qualquer forma contorna o
  bloqueio (limitação documentada).

## Rotinas semanais (Etapa 2.5)

- `Schedule`: perfil, dias (`WeekDays`, bit = `DayOfWeek`), início e fim em **hora local** (minutos
  inteiros), ativa/desativada. Fim < início = termina no dia seguinte; a ocorrência pertence ao dia
  em que começa.
- Ocorrências são calculadas em UTC com o fuso de `TimeProvider.LocalTimeZone`:
  - horário inexistente (adiantamento do horário de verão) avança até o primeiro minuto válido;
  - horário ambíguo (atraso) usa a primeira ocorrência;
  - a duração real segue o relógio (pode ter 1 h a mais/menos). Por isso `FocusSession` aceita até
    25 h (`MaxSessionDuration`); o temporizador manual continua limitado a 24 h.
- `ScheduleRunner` (iniciado depois de `RestoreSessions`):
  - para cada rotina ativa com ocorrência em andamento, chama `FocusService.StartScheduledSession`;
  - um timer aponta para o próximo início, no máximo 1 min depois (cobre suspensão, mudança de
    relógio ou fuso);
  - mudanças em rotinas/perfis e o fim de qualquer sessão disparam nova verificação.
- `FocusService.StartScheduledSession` é a autoridade:
  - uma sessão por perfil (serializado com o início manual por `_startGate`);
  - **no máximo uma sessão por ocorrência**: `focus_sessions` guarda `schedule_id` e
    `occurrence_start_utc`, então encerrar antes do fim (respeitando o nível) não recomeça a mesma
    ocorrência, nem após reiniciar;
  - a sessão começa "agora" (o app pode abrir no meio da rotina) e termina no fim da ocorrência,
    com snapshot do perfil.
- Sessão manual ativa no início da rotina: a rotina é pulada até ela terminar (o `SessionEnded`
  reavalia) e então cobre o restante. Rotinas de perfis diferentes combinam bloqueios como sessões
  simultâneas.
- `ScheduleService`: criar é sempre permitido; editar, desativar e excluir são recusados com sessão
  rigorosa ativa do perfil. Mudanças valem para as próximas ocorrências (a sessão em andamento usa o
  snapshot).

## Sites e extensão do Brave (Etapa 3)

```text
Brave (extensão MV3) ⇄ Native Messaging (stdin/stdout) ⇄ FocusGuard.NativeHost.exe ⇄ Named Pipe ⇄ FocusGuard (motor)
```

- **Regras**:
  - `WebsiteRule` (Domain): host normalizado (minúsculas, IDN→ASCII, sem `www.`), subdomínios
    sim/não, prefixo de caminho e exceção;
  - `WebsitePattern.TryParse` valida o texto digitado;
  - as regras ficam no perfil (`website_rules`, migração v3) e na sessão (`session_website_rules`,
    snapshot);
  - uma sessão precisa de um programa **ou** de um site bloqueado.
- **Contrato** (`Application/Web/WebProtocol.cs`, versão 1):
  - JSON UTF-8 com prefixo de 32 bits little-endian, igual no Native Messaging e no pipe;
  - pedidos (≤ 64 KB): `hello` e `getState`. Respostas (≤ 1 MB): `hello`, `state`, `status`, `error`;
  - **não existe comando de escrita**: a extensão não encerra sessões nem altera regras.
- **Motor** (`WebBridge` + `WebPipeServer`, no processo desktop até a Etapa 4):
  - pipe `FocusGuard.Web.v1` com `PipeOptions.CurrentUserOnly`, até 8 clientes e buffers de 64 KB
    (com buffer zero, escritas simultâneas nos dois lados travavam);
  - mensagem malformada encerra a conexão;
  - a cada início ou fim de sessão, o estado é enviado a todos os clientes;
  - sem portas TCP.
- **NativeHost**:
  - repassa os pedidos válidos e o estado; stdout é exclusivo do protocolo, logs vão em UTF-8 para
    stderr;
  - sem o FocusGuard aberto, envia `status: connected=false` e reconecta a cada 3 s;
  - frame inválido (tamanho) → erro e saída com código 1; stdin fechado → saída 0;
  - `allowed_origins` restringe ao ID fixo da extensão.
- **Extensão** (`extension/`, TypeScript sem bundler):
  - `rules.ts`: correspondência e precedência. Uma URL é bloqueada se alguma sessão ativa tem bloqueio
    correspondente **e** nenhuma exceção da **mesma** sessão corresponde.
  - **Compilação para DNR**:
    - os padrões das regras são fechados por interseção (host mais específico × caminho mais longo);
    - cada padrão vira uma regra `redirect` ou `allow` com prioridade igual à sua especificidade;
    - o padrão mais específico que corresponde a uma URL determina exatamente quais regras originais
      correspondem, então a decisão do DNR é sempre a correta;
    - uma exceção de um perfil nunca libera o bloqueio de outro, mesmo com `allow` (que no DNR é
      global);
    - os testes simulam o DNR e comparam com a regra de precedência;
    - a regex RE2 corresponde à URL inteira, e o redirect usa `regexSubstitution` para levar a URL
      original no fragmento da página de bloqueio;
    - a atualização é atômica (remove todas e adiciona todas) e os IDs são determinísticos;
    - o limite é de 1.000 regras; ao truncar, mantém os bloqueios mais gerais.
  - `background.ts` (service worker):
    - mantém a porta nativa (que também mantém o worker vivo) e reconecta com backoff de 2 s a
      60 s, mais um alarme de 1 min;
    - guarda o último estado válido em `chrome.storage.local`;
    - um alarme no próximo fim de sessão reaplica as regras, o que libera os sites mesmo
      desconectado;
    - SPAs (`webNavigation.onHistoryStateUpdated`), abas já abertas (verificadas ao aplicar regras)
      e `onCommitted` como rede de segurança redirecionam com `tabs.update`.
  - `protocol.ts` valida tudo o que chega; um estado inválido é descartado inteiro.
  - `blocked.html` mostra perfil, tipo (sessão/rotina), horário e contagem, e volta ao endereço
    original quando a sessão termina.
- **ID fixo**:
  - `key` (chave pública RSA) no manifesto → ID `bahlafldgojiijhcpplonckaegaepgnj`;
  - a chave privada não foi guardada (desnecessária para extensão não empacotada);
  - registro do host por `installer/register-native-host.ps1` (HKCU).

## Serviço e Named Pipes (Etapa 4)

```text
Painel (FocusGuard.exe, usuário) ⇄ pipe FocusGuard.Control.v1 ⇄ FocusGuard.Worker (serviço, SYSTEM) ⇄ SQLite (%ProgramData%)
Brave ⇄ Native Messaging ⇄ FocusGuard.NativeHost.exe (usuário) ⇄ pipe FocusGuard.Web.v1 ⇄ FocusGuard.Worker
```

- **Worker** (`FocusGuard.Worker`, `Microsoft.Extensions.Hosting.WindowsServices`):
  - como serviço:
    - roda como LocalSystem, com início automático e reinício após falha (configurado pelo
      `install-service.ps1`);
    - dados em `%ProgramData%\FocusGuard`, só para SYSTEM e Administradores;
    - `--owner-sid` define o único usuário que pode usar os pipes;
  - em modo console (desenvolvimento): dados e pipes do usuário atual;
  - `EngineService` (hosted service), na ordem:
    - marca a instância (evento global);
    - abre o banco; se estiver corrompido, move para backup, recria e avisa o painel por
      `StorageNotice`;
    - restaura as sessões;
    - inicia rotinas e os dois pipes;
  - parar o serviço não encerra sessões (ficam salvas).
- **Contrato do painel** (`Application/Control`, versão 1):
  - mesmo framing do contrato web; pedido `{id, command, args}` → resposta `{id, result|error}`;
  - o motor envia `state` completo a cada mudança e `event` para notificações (`processBlocked`,
    `sessionEnded`, `scheduledSessionStarted`);
  - `hello` com a versão é obrigatório antes de qualquer comando;
  - argumentos validados: GUIDs não vazios, enums só por nome e definidos, dias da semana válidos;
  - comando desconhecido → `unknown-command`; envelope malformado ou acima de 64 KB → conexão
    encerrada;
  - não há comando genérico nem execução arbitrária; os comandos são os casos de uso existentes
    (perfis, programas, sites, rotinas, sessões, desbloqueio);
  - o `ControlDispatcher` só traduz; as regras (níveis, sessão rigorosa) continuam nos serviços.
- **O que o painel faz no contexto do usuário:**
  - resolve atalhos `.lnk` (como SYSTEM, variáveis como `%USERPROFILE%` apontariam para outro
    perfil) e lista os programas abertos (o serviço não vê as janelas da sessão do usuário);
  - o motor só aceita `.exe` e revalida existência, caminho canônico e proteção; nome e atalho de
    origem são só exibição (validados);
  - o estado enviado ao painel nunca contém o hash da senha (`HasPassword`).
- **Autenticação e autorização dos pipes** (`Infrastructure/Pipes`):
  - ACL com leitura e escrita só para os usuários autorizados, controle total para o próprio motor e
    **negação para a rede** (SID `NETWORK`);
  - o servidor confere a identidade do cliente (impersonação em nível de *identificação*, após a
    primeira mensagem); cliente fora da lista é desconectado sem resposta;
  - limite de 8 conexões e de tamanho por mensagem; 10 s para a primeira mensagem;
  - sem nenhuma instância aberta, o servidor cria o pipe com `FirstPipeInstance` e falha se outro
    processo já usa o nome.
- **O cliente confere o servidor** (`PipeServerVerifier`), para que outro usuário não crie um pipe com
  o mesmo nome e receba comandos ou senhas:
  - pelo PID do processo do servidor (`GetNamedPipeServerProcessId`);
  - com o serviço instalado, só aceita o PID do serviço `FocusGuard`, consultado no SCM;
  - sem o serviço, aceita processo do próprio usuário (modo console);
  - pipes com nome trocado por variável (testes) aceitam o próprio usuário;
  - os clientes se conectam com `TokenImpersonationLevel.Identification`: o servidor não pode agir
    em nome do usuário.
- **Painel** (`ControlClient`):
  - reconecta a cada 2 s, refaz o `hello` e recebe o estado;
  - sem conexão, mostra um aviso no topo e desabilita os comandos;
  - comandos são assíncronos, com prazo de 30 s;
  - fechar o painel não afeta o bloqueio.
- **NativeHost:**
  - deixou de usar `PipeOptions.CurrentUserOnly`, que exige servidor do mesmo usuário (o servidor
    agora é SYSTEM);
  - usa a mesma verificação de servidor.

## Níveis de desbloqueio (validados no `FocusService`, não na UI)

`BlockingEngine.End` é `internal`: a UI só consegue encerrar uma sessão por
`FocusService.TryEndSession`, que aplica a política **do snapshot da sessão**.

| Nível | Regra no serviço |
|---|---|
| Normal | Encerra imediatamente. |
| Moderado | `RequestUnlock` inicia espera de 60 s; `TryEndSession` antes disso → `WaitRequired`. Após liberar, há 5 min para confirmar. |
| Difícil | `RequestUnlock` gera texto aleatório de 300 caracteres (`RandomNumberGenerator`, sem caracteres ambíguos); só o texto exato encerra. Novo pedido gera novo texto. |
| Protegido | Senha verificada contra hash PBKDF2-SHA256 (600.000 iterações, salt de 16 bytes, comparação em tempo constante). 5 erros → bloqueio de 60 s. |
| Rigoroso | `NotAllowed`. `ProfileService` recusa remover regras, reduzir o nível e excluir o perfil enquanto houver sessão rigorosa ativa dele. |

Sair do FocusGuard suspende o bloqueio; por isso o menu da bandeja só permite sair sem sessão
ativa ou com sessões de nível Normal (com confirmação). Logoff/desligamento do Windows nunca são
bloqueados.

## Persistência (SQLite)

- `%LOCALAPPDATA%\FocusGuard\focusguard.db` (ou `FOCUSGUARD_DATA_DIR`). WAL, `foreign_keys=ON`,
  conexão por operação (com pooling), comandos sempre parametrizados, transações em gravações
  com várias linhas.
- Migrações versionadas em `SqliteMigrations` (versão em `PRAGMA user_version`), aplicadas em
  transação. Banco de versão mais nova é recusado. `PRAGMA quick_check` na abertura.
- Recuperação: se o arquivo não abre, o app oferece movê-lo para `focusguard.db.corrompido-<data>`
  e criar um novo (nada é apagado).

Esquema (v1 + v2 + v3):

| Tabela | Conteúdo |
|---|---|
| `profiles` | id, nome (único, sem distinção de caixa), `unlock_level`, `password_hash` (só hash), ordem. Política de desbloqueio embutida no perfil (equivale ao `UnlockPolicy` do modelo). |
| `application_rules` | regras por perfil; índice único `(profile_id, executable_path COLLATE NOCASE)`. |
| `focus_sessions` | snapshot: nome do perfil, início/fim UTC, nível e hash da senha, fim real e motivo. `profile_id` vira NULL se o perfil for excluído (histórico preservado). |
| `session_application_rules` | regras copiadas no início da sessão. |
| `schedules` (v2) | rotinas: perfil (exclusão em cascata), `days` (bitmask), `start_minute`/`end_minute` locais, `is_enabled`. |
| `website_rules` (v3) | sites do perfil: host, `include_subdomains`, `path`, `is_exception`; índice único por alvo; cascata com o perfil. |
| `session_website_rules` (v3) | sites copiados no início da sessão. |
| `focus_sessions` (v2) | + `schedule_id`, `occurrence_start_utc` (sem FK, preserva histórico); `kind` = 1 para rotina. |

`UsageRecord` só entra quando houver limites diários (Etapa 5). Dados ilegíveis são tratados de
forma conservadora: nível desconhecido ou hash de senha corrompido → sessão tratada como Rigorosa
(não encerra antes, mas expira normalmente).

## Log local

`FileLoggerProvider` grava em `logs\engine.log` (motor) e `logs\desktop.log` (painel), UTF-8, rotação por tamanho (1 MB, 5 arquivos
antigos). Falhas de escrita são ignoradas. Senhas, textos de desbloqueio e hashes nunca são
registrados (`PasswordHash.ToString()` devolve só o nome do algoritmo).

## Concorrência

- `BlockingEngine`: `_gate` protege o estado; `_lifecycleGate` serializa início/fim. Parar o
  monitor acontece **fora** de `_gate`. Handlers que detectam expiração antecipam o timer da sessão
  em vez de encerrá-la diretamente (evita reentrância/deadlock com `monitor.Stop()`).
- `FocusService`: estado dos desafios sob lock próprio; verificação PBKDF2 fora do lock. A UI chama
  operações lentas (hash de senha, listagem de processos) via `Task.Run`.
- Eventos são disparados fora dos locks; a UI usa `Dispatcher.BeginInvoke`.

## Proteções

- `ProtectedExecutables`: recusa executáveis essenciais (pasta do Windows, Explorer, Gerenciador de
  Tarefas, terminais, Narrador/Lupa/teclado virtual, Defender, `dotnet`, o próprio FocusGuard). O
  seletor de "programas em execução" aplica o mesmo filtro.
- `WindowsProcessController` nunca encerra PID 0/4 nem o próprio processo.
- Falhas de acesso (processo elevado) são reportadas uma vez e o PID não é retentado.
- Atalhos são lidos com `IShellLinkW::GetPath` (sem `Resolve`, sem executar, argumentos ignorados).

## Decisões relevantes

| Decisão | Motivo |
|---|---|
| TFM `net9.0` centralizado (`FocusGuardTfm`) | SDK 10 ausente; usuário optou por começar em net9 e migrar depois. |
| Pacotes `Microsoft.Extensions.*`/`System.Management`/`Microsoft.Data.Sqlite` 10.0.15 | Suportam net8+/net9 e já estão alinhados ao alvo net10. |
| Central Package Management | Versões fixadas em um só lugar. |
| Identidade = caminho completo normalizado, sem distinção de caixa | Requisito: não bloquear só por nome. |
| Snapshot do perfil na sessão | Editar o perfil nunca enfraquece a sessão em andamento. |
| Sessões simultâneas = uma por perfil | Combina bloqueios; encerrar uma não libera regras de outra. |
| Repositórios síncronos | Operações locais curtas; simplifica o motor orientado a eventos. A borda (pipes) é assíncrona; o servidor executa cada pedido fora da thread de leitura. |
| Log em arquivo próprio (sem Serilog) | Requisito simples (rotação por tamanho) sem nova dependência. |
| Rotina = sessão com origem (rotina + ocorrência) | Reaproveita motor, snapshot, níveis e restauração; a origem impede reinício da ocorrência. |
| Horários de rotina em hora local, ocorrências em UTC | O usuário pensa em "9h às 18h"; persistir/comparar em UTC evita ambiguidades. |
| Extensão só leitura; contrato JSON com framing de 32 bits também no pipe | O motor continua a autoridade; um único framing para validar. |
| DNR compilado por fecho de interseção + prioridade por especificidade | Precedência por perfil exata mesmo com `allow` global do DNR. |
| TypeScript 5.9.3 (não 7.x) e `@types/chrome` 0.3.7, sem bundler | Versões maduras e fixadas; módulos ES nativos no service worker. |
| Motor como serviço LocalSystem; painel e NativeHost como clientes | Fechar o painel não suspende o bloqueio; o serviço encerra processos elevados e usa eventos WMI do kernel. |
| Binário do serviço copiado para `%ProgramFiles%`, dados em `%ProgramData%` com ACL própria | Um usuário comum não troca o executável que roda como SYSTEM nem edita o banco. |
| ACL + identidade do cliente + verificação do servidor nos pipes | Defesa em camadas: só o dono usa os pipes, sem rede, e os clientes não falam com impostores. |
| Atalhos e lista de programas resolvidos no painel | Contexto do usuário (perfil, janelas); o motor só revalida `.exe`. |
| Banco corrompido no serviço → backup + banco novo + aviso | Sem UI no serviço; esperar uma decisão deixaria o computador sem proteção. O arquivo antigo é preservado. |
| PBKDF2-SHA256 600k (BCL) | Algoritmo apropriado disponível sem dependências; parâmetros no próprio hash permitem evoluir. |
