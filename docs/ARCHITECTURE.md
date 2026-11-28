# Arquitetura do FocusGuard

## Camadas (dependências apontam para dentro)

```text
Desktop (WPF) ──► Infrastructure (Windows, SQLite, log) ──► Application ──► Domain
      └──────────────────────────────────────────────────►  (FocusService, ProfileService)
```

| Projeto | Responsabilidade | Depende de |
|---|---|---|
| `FocusGuard.Domain` (`net9.0`) | Regras puras: `ExecutablePath`, `ApplicationRule(Set)`, `ProtectedExecutables`, `Profile`, `Schedule` (rotina semanal, ocorrências em UTC), `FocusSession` (snapshot), `UnlockPolicy`/`UnlockLevel`, `PasswordHash` (PBKDF2). Sem WPF, SQLite ou APIs do Windows. | — |
| `FocusGuard.Application` (`net9.0`) | `BlockingEngine` (várias sessões), `FocusService` (sessões e desbloqueio), `ProfileService` (perfis/regras), `ScheduleService` (rotinas), `ScheduleRunner` (inicia sessões de rotina), `RuleRegistrationService`; portas `IProcessMonitor`, `IProcessController`, `IExecutableResolver`, `IProfileRepository`, `ISessionRepository`, `IScheduleRepository`. | Domain, Logging.Abstractions |
| `FocusGuard.Infrastructure` (`net9.0-windows`) | `WmiProcessMonitor`, `WindowsProcessController` (Win32), `WindowsExecutableResolver` (COM ShellLink), `SqliteDatabase` + repositórios, `FileLoggerProvider`, `FocusGuardPaths`; `AddFocusGuardEngine()` para DI. | Application, System.Management, Microsoft.Data.Sqlite |
| `FocusGuard.Desktop` (`net9.0-windows`, WPF) | View models (CommunityToolkit.Mvvm), janela, diálogos, bandeja (Hardcodet.NotifyIcon.Wpf), instância única. | Infrastructure |

O motor (`BlockingEngine` + `FocusService` + `ProfileService` + `ScheduleService`/`ScheduleRunner`) não conhece a UI: na Etapa 1–2 roda
no processo desktop; na Etapa 4 a mesma composição (`AddFocusGuardEngine`) será hospedada no
Worker (Windows Service) e o desktop passará a falar com ele via Named Pipes.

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

Esquema (v1 + v2):

| Tabela | Conteúdo |
|---|---|
| `profiles` | id, nome (único, sem distinção de caixa), `unlock_level`, `password_hash` (só hash), ordem. Política de desbloqueio embutida no perfil (equivale ao `UnlockPolicy` do modelo). |
| `application_rules` | regras por perfil; índice único `(profile_id, executable_path COLLATE NOCASE)`. |
| `focus_sessions` | snapshot: nome do perfil, início/fim UTC, nível e hash da senha, fim real e motivo. `profile_id` vira NULL se o perfil for excluído (histórico preservado). |
| `session_application_rules` | regras copiadas no início da sessão. |
| `schedules` (v2) | rotinas: perfil (exclusão em cascata), `days` (bitmask), `start_minute`/`end_minute` locais, `is_enabled`. |
| `focus_sessions` (v2) | + `schedule_id`, `occurrence_start_utc` (sem FK, preserva histórico); `kind` = 1 para rotina. |

`WebsiteRule` entra em migração da Etapa 3. Dados ilegíveis são tratados de
forma conservadora: nível desconhecido ou hash de senha corrompido → sessão tratada como Rigorosa
(não encerra antes, mas expira normalmente).

## Log local

`FileLoggerProvider` grava em `logs\focusguard.log` (UTF-8), rotação por tamanho (1 MB, 5 arquivos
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
| Repositórios síncronos | Operações locais curtas; simplifica o motor orientado a eventos. A Etapa 4 (pipes) será assíncrona na borda. |
| Log em arquivo próprio (sem Serilog) | Requisito simples (rotação por tamanho) sem nova dependência. |
| Rotina = sessão com origem (rotina + ocorrência) | Reaproveita motor, snapshot, níveis e restauração; a origem impede reinício da ocorrência. |
| Horários de rotina em hora local, ocorrências em UTC | O usuário pensa em "9h às 18h"; persistir/comparar em UTC evita ambiguidades. |
| PBKDF2-SHA256 600k (BCL) | Algoritmo apropriado disponível sem dependências; parâmetros no próprio hash permitem evoluir. |
