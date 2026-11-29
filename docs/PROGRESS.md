# Progresso do FocusGuard

> Ponto de retomada para novas sessões. Leia também `CLAUDE.md` (especificação) e
> `docs/ARCHITECTURE.md`.

## Situação atual

- **Etapa autorizada:** 4 — Windows Service e proteção (usuário, 2026-11-28: "pode publicar sim,
  aí começa a etapa 4 em sequencia").
- **Status da Etapa 4:** implementada, com testes automatizados aprovados. Serviço instalado em
  2026-11-29 (eu rodei o instalador elevado; o usuário aceitou o UAC). Verificado: 4.1, 4.2, 4.7, 4.8
  e a conexão da extensão (parte do 4.13). Commit e push autorizados; resultados do
  roteiro 4.3–4.16 (inclui reiniciar o Windows) não foram informados.
- **Status da Etapa 3:** implementada, com testes automatizados aprovados. No Brave real, o
  usuário confirmou a conexão da extensão com o app depois da correção da chave do registro
  ("funcionou, pode commitar") e autorizou o commit. Ele não detalhou a execução do roteiro
  3.1–3.15; resultados manuais além da conexão não foram informados.
- **Etapa 2.5 (rotinas):** aprovada pelo usuário ("perfeito") e commitada com autorização. O
  usuário não detalhou a execução do roteiro R.1–R.14; resultados manuais não foram informados.
- **Etapa 2:** concluída; validada manualmente pelo usuário em 2026-11-28 ("funcionou tudo").
- **Git:** Etapa 1 `b6c8c14`; Etapa 2 `afebabc`; Etapa 2.5 `b87ca8c`; Etapa 3 `2e1e3f8`
  (autorizados); Etapa 4 commitada e enviada ao GitHub com autorização do usuário (2026-11-29:
  "pode commitar e subir pro meu git pessoal"). O usuário não relatou o roteiro 4.3–4.16.
- **GitHub:** o usuário criou `https://github.com/AldairRM/FocusGuard` (privado) e autorizou
  publicar (2026-11-28). `origin` configurado e `main` enviado até `2e1e3f8`. Push das próximas
  etapas só com autorização.
- **Última atualização:** 2026-11-28.

## Ambiente verificado

| Item | Valor |
|---|---|
| SO | Windows 10 Education 10.0.19045, x64 |
| .NET SDK | 9.0.315 (runtimes 8.0.28 e 9.0.17, incl. WindowsDesktop). **SDK 10 ausente.** |
| Git | 2.54.0, branch `main` |
| GitHub CLI | não instalado (credenciais do GitHub no Git Credential Manager) |
| NuGet | nuget.org acessível |
| Node.js / npm | 24.18.0 / 11.16.0 (npmjs acessível) |
| Brave | instalado (`C:\Program Files\BraveSoftware\Brave-Browser`) |

## Etapa 1 — Protótipo funcional de programas ✅

Concluída e validada manualmente pelo usuário em 2026-11-27 ("testes manuais feitos"; não detalhou
falhas nem o teste com a Steam S.1–S.3). Commit `b6c8c14`.

## Etapa 4 — Serviço do Windows e proteção (autorizada em 2026-11-28)

| Item | Status | Evidência |
|---|---|---|
| Worker (`FocusGuard.Worker`): serviço (`AddWindowsService`) ou console; banco, restauração, rotinas e pipes no `EngineService` | ✅ código / ⏳ manual 4.1–4.6 | `Worker_process_restores_the_session_after_a_crash_and_refuses_a_second_instance` (processo real, modo console) |
| Contrato do painel v1 (hello obrigatório, comandos tipados, argumentos validados, estado + eventos por push) | ✅ | `ControlDispatcherTests` (15), `Client_controls_the_engine_and_receives_pushed_state` |
| Comandos inválidos ou desconhecidos rejeitados; envelope malformado/grande encerra a conexão | ✅ | `Invalid_arguments_and_unknown_commands_*`, `Malformed_envelopes_*`, `Pipe_enforces_hello_and_closes_*` |
| Autorização: ACL por usuário (dono), negação para a rede, identidade conferida no servidor | ✅ código / ⏳ manual (outro usuário) | `Unauthorized_users_are_disconnected_without_any_response` (servidor recusa SID fora da lista) |
| Cliente confere o servidor (serviço pelo SCM ou processo do próprio usuário) | ✅ | `Verifier_trusts_own_process_only_on_non_default_pipes_when_the_service_is_installed` |
| Regras de negócio no motor via pipe (rigoroso, protegido, difícil) | ✅ | `Strict_session_cannot_be_ended_or_weakened_through_the_pipe`, `Protected_*`, `Hard_*` |
| Estado sem hash de senha | ✅ | `State_never_contains_the_password_hash` |
| Programas: atalho resolvido no painel; motor só aceita `.exe` e revalida | ✅ | `Applications_from_the_panel_must_be_executables_and_are_revalidated` |
| Painel como cliente: reconexão, aviso no topo, comandos desabilitados sem serviço, notificações por evento | ✅ código / ⏳ manual 4.2–4.5, 4.9 | Smoke com Worker e painel reais (capturas: conectado, queda, reconexão) |
| NativeHost com motor SYSTEM (sem `CurrentUserOnly`; verificação do servidor) | ✅ código / ⏳ manual 4.13 | `Native_host_*` (3 testes com processo real) |
| Instalação do serviço (Program Files, ProgramData com ACL, cópia do banco, recuperação, `--owner-sid`) | ✅ instalado em 2026-11-29 (a pedido do usuário, UAC aceito por ele) | `Running`/`Automatic`; `qfailure`: reiniciar 5 s/10 s/60 s; banco copiado; usuário comum: `ProgramData` acesso negado e `Stop-Service` recusado; painel conectado ao serviço; extensão do Brave conectada via serviço |
| Reiniciar o Windows restaura a sessão; fechar o painel não encerra a proteção | ⏳ manual 4.4–4.6 | Coberto em modo console pelo teste de queda e restauração do Worker |
| Aceite manual (roteiro 4.1–4.16) | ⏳ pendente (usuário) | — |

### Comandos executados e resultados reais (2026-11-28)

```text
dotnet build (solução)            → 0 erros de código; 30 avisos e 6 erros só de cópia (MSB3021/3026/3027):
                                    o FocusGuard da Etapa 3 aberto pelo usuário (PID 9452) trava
                                    src\FocusGuard.Desktop\bin. Não foi encerrado.
dotnet build Desktop -o artifacts\desktop-smoke → 0 avisos, 0 erros
dotnet test UnitTests             → 225/225 (antes 210)
dotnet test IntegrationTests      → 38/38 (antes 32), 3 execuções seguidas estáveis (~15 s)
npm run typecheck / npm test      → sem erros / 22/22; npm run build → extension\dist
dotnet publish Worker -c Release -o artifacts\worker → ok
install-service.ps1 -WhatIf       → dono S-1-5-21-…-1001; cópia, ACL, migração do banco, registro e
                                    início simulados; aviso para fechar o painel aberto; nada criado
uninstall-service.ps1 -WhatIf     → "Serviço FocusGuard não está instalado"
smoke (Worker console + painel, dados e pipes isolados) → migrações 1–3, pipes aguardando; painel
                                    conectado; Worker morto → aviso no topo e comandos desabilitados;
                                    novo Worker → reconexão automática
register-native-host.ps1          → executado de novo: o NativeHost agora sai em net9.0-windows
```

Instalação real (2026-11-29): `dotnet build` com 4 erros só de cópia (NativeHost aberto pelo Brave,
PID 1976, não encerrado); UnitTests 225/225; `dotnet publish` ok; `install-service.ps1` elevado →
"Serviço FocusGuard em execução", banco copiado de `%LOCALAPPDATA%`. Verificações como usuário comum:
`Get-Service` Running/Automatic, `sc.exe qfailure` com 3 reinícios, `ProgramData` com acesso negado,
`Stop-Service` recusado. Painel aberto: conectado, perfis migrados, "Extensão do Brave: conectada".

**Ainda não testado de verdade:** reinício do Windows, acesso por outro usuário, fonte WMI `Win32_ProcessStartTrace` como SYSTEM e a
extensão do Brave falando com o serviço. Tudo isso está no roteiro 4.1–4.16.

Problemas encontrados e corrigidos:
- **Falha de inicialização do Worker:** `RunAsync` descarta o host quando a inicialização falha, então
  o log da falha quebrava com `ObjectDisposedException` (saída -532462766 em vez de 1). O logger
  passou a ser obtido antes. Achado pelo teste de segunda instância.
- **Teste de ACL:** com o servidor rodando como o próprio usuário, o dono do pipe sempre consegue
  abrir. O teste passou a verificar a recusa pela identidade no servidor; a recusa pela ACL (servidor
  SYSTEM) fica para o manual.
- **Precisão:** o banco guarda milissegundos; o teste de restauração compara o fim com tolerância de
  1 ms (o fim não muda, a contagem não reinicia).
- **Console do Worker:** acentos ilegíveis na página de código padrão; a saída passou a ser UTF-8.

### Decisões (Etapa 4)

- **Motor e clientes:**
  - o motor sai do painel: `FocusGuard.Worker` roda como serviço LocalSystem (ou console no
    desenvolvimento);
  - o painel e o NativeHost são só clientes; fechar o painel não afeta o bloqueio;
  - o menu da bandeja passou a "Fechar o painel".
- **Onde ficam as coisas:**
  - binário do serviço em `%ProgramFiles%\FocusGuard\Worker` (copiado pelo instalador), para que
    o usuário comum não troque um executável que roda como SYSTEM;
  - dados em `%ProgramData%\FocusGuard` com ACL só SYSTEM e Administradores;
  - na primeira instalação, o banco do usuário é **copiado** (não movido).
- **Autorização:** só o usuário dono (`--owner-sid`, padrão: o usuário conectado ao console) usa os
  pipes. Administradores podem parar o serviço; isso é a recuperação de emergência documentada.
- **Contrato:** contrato próprio do painel (v1), separado do contrato web (só leitura).
- **Contexto do usuário:**
  - atalhos `.lnk` e a lista de programas abertos são resolvidos no painel;
  - o motor revalida o `.exe`.
- **Falhas e instâncias:**
  - banco corrompido no serviço: backup automático, banco novo e aviso no painel (sem UI para
    perguntar);
  - modo console: recusa iniciar se já há motor (evento global), mas o serviço nunca se recusa,
    para que um objeto com o mesmo nome não bloqueie a proteção;
  - com o serviço instalado, painel e NativeHost só confiam no PID do serviço (nos pipes padrão).
- **Desenvolvimento:**
  - logs separados: `engine.log` (motor) e `desktop.log` (painel);
  - a instância única do painel considera o nome do pipe trocado por variável, para testes
    isolados.
- **Fora da Etapa 4:** inicialização automática do painel no login fica para a Etapa 6
  (configurável). O serviço já inicia com o Windows.
- **Pacote novo:** `Microsoft.Extensions.Hosting.WindowsServices` 10.0.15, a mesma versão das
  demais `Microsoft.Extensions.*`.

## Etapa 3 — Extensão do Brave (autorizada em 2026-11-28)

| Item | Status | Evidência |
|---|---|---|
| Regras de sites por perfil (domínio, subdomínios, caminho, exceção), normalização e validação | ✅ código / ⏳ manual 3.2 | `WebsitePatternTests`, `WebsiteRuleTests` |
| Persistência (migração v3) e snapshot na sessão; sessão só com sites | ✅ | `Website_rules_round_trip_*`, `Profile_with_only_sites_can_start_*` |
| Rigoroso: recusa exceção nova e remoção de bloqueio; aceita reforços | ✅ código / ⏳ manual 3.12 | `Strict_session_blocks_weakening_site_changes` |
| Contrato local v1 (framing 32 bits LE, JSON, limites, só leitura) | ✅ | `Framing_round_trips_*`, `Bridge_answers_only_valid_read_requests`, testes TS de protocolo |
| Named Pipe (usuário atual, push de estado, mensagem inválida encerra) | ✅ | `Pipe_answers_requests_and_pushes_state_changes` |
| NativeHost real: hello, relay de estado, aviso de desconexão, saída limpa, rejeição de frame inválido | ✅ | `Native_host_*` (processo real); smoke com app real via Node |
| Correspondência e precedência (`youtube.com` ≠ `notyoutube.com`, caminho por segmento, exceção só no próprio perfil) | ✅ código / ⏳ manual 3.6, 3.7 | `extension/test/rules.test.ts` |
| DNR: decisão das regras compiladas = regra de precedência (cenários com 1–3 perfis aninhados) | ✅ código / ⏳ manual 3.3 | simulação DNR nos testes TS |
| SPA (YouTube Shorts), abas já abertas, expiração offline, persistência das últimas regras, reconexão | ✅ código / ⏳ manual 3.4, 3.5, 3.8–3.11 | Sem teste automatizado no navegador (exige Brave) |
| Página de bloqueio (perfil, rotina/sessão, horário, contagem, volta sozinha) e popup | ✅ código / ⏳ manual | — |
| Registro do host (HKCU) por script | ✅ executado em 2026-11-28 (a pedido do usuário) | chave HKCU e manifesto verificados; `allowed_origins` = ID fixo |
| UI: abas Programas/Sites, diálogo de site, status "Extensão do Brave" | ✅ código / ⏳ manual 3.1 | Capturas do smoke test |
| Conexão extensão ⇄ NativeHost ⇄ app no Brave real | ✅ manual | Usuário, 2026-11-28: "funcionou" |
| Aceite manual (roteiro 3.1–3.15) | ⏳ resultados não informados | — |

### Comandos executados e resultados reais (2026-11-28)

```text
dotnet build                     → 0 avisos, 0 erros
dotnet test                      → UnitTests: 210/210 (antes 175) · IntegrationTests: 32/32 (antes 28), ~13 s
                                   (integração executada 3 vezes seguidas: estável)
cd extension; npm install        → typescript 5.9.3, @types/chrome 0.3.7, @types/node 24.19.2 (locais)
npm run typecheck                → sem erros
npm test                         → 22/22 (protocolo, correspondência, regex, compilação DNR)
npm run build                    → extension\dist (manifest, background, blocked, popup, rules, store, protocol)
register-native-host.ps1 -WhatIf → simulação correta; nenhuma chave/arquivo criado (verificado)
register-native-host.ps1        → executado a pedido do usuário: manifesto em %LOCALAPPDATA%\FocusGuard\native-host,
                                   chave HKCU\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.focusguard.host
                                   → Brave: "Specified native messaging host not found" (relatado pelo usuário)
register-native-host.ps1 (corrigido) → chave HKCU\Software\Google\Chrome\NativeMessagingHosts\com.focusguard.host;
                                   chave antiga removida (verificado)
smoke (app real, dados isolados) → migração 3 aplicada; pipe aguardando; aba Sites e diálogo renderizados;
                                   NativeHost real (via Node) recebeu status/hello/state do app e saiu com 0;
                                   UI mostrou "Extensão do Brave: conectada"
```

**Não testado no Brave real:** os testes no navegador (DNR, SPA, página de bloqueio, popup,
registro do host) dependem de carregar a extensão e registrar o host, o que fica para o roteiro
3.1–3.15 do usuário.

Problemas encontrados e corrigidos:
- **Deadlock no pipe:**
  - causa: `NamedPipeServerStream` usa buffer zero por padrão, então cada escrita espera a leitura
    do outro lado; servidor (resposta ao hello) e host (pedido getState) escreviam ao mesmo tempo
    e travavam;
  - correção: buffers de 64 KB;
  - como foi encontrado: o teste com o NativeHost real.
- **Ordem do snapshot:** as regras da sessão eram lidas sem `ORDER BY`, então a ordem variava
  (pela chave GUID). Agora são lidas por `rowid`.
- **Corrida no teste:** o estado inicial podia chegar antes da resposta ao hello; o teste passou a
  pedir o estado de novo.
- **stderr do host:** usava a página de código do console. Agora sai em UTF-8.
- **Script de registro:** no PowerShell 5.1, `$PSScriptRoot` fica vazio nos parâmetros. O caminho
  padrão passou a ser calculado no corpo do script.
- **Ambiente de teste:** o PowerShell 5.1 insere BOM no stdin de processos filhos. O host rejeitou
  o frame corretamente; o smoke foi refeito com Node, que escreve bytes crus como o navegador.

### Decisões (Etapa 3)

- **Motor e extensão:**
  - o motor continua no processo desktop: o pipe é servido pelo app até a Etapa 4 (Worker);
  - a extensão é só leitura: nenhum comando altera sessões ou regras.
- **Normalização dos endereços:**
  - `www.` é ignorado nos dois lados;
  - o caminho não distingue maiúsculas e é prefixo por segmento;
  - `*` só no início (`*.site.com`, força subdomínios) ou no fim do caminho;
  - consulta e fragmento são ignorados;
  - IDN é convertido para ASCII (mesmo resultado em .NET e no navegador).
- **Precedência:**
  - exceção vale só no próprio perfil;
  - uma sessão só com exceções não bloqueia nada (`NoRules`).
- **Rigoroso:** criar exceção e remover bloqueio são recusados; adicionar bloqueio e remover exceção
  são permitidos.
- **DNR:**
  - só `main_frame`; iframes de terceiros não são bloqueados (documentado);
  - limite de 1.000 regras.
- **Identidade da extensão e registro do host:**
  - ID fixo pela chave pública no manifesto; a chave privada não foi gerada nem guardada em
    arquivo;
  - host registrado no HKCU, com `allowed_origins` restrito ao ID;
  - a chave é `HKCU\Software\Google\Chrome\NativeMessagingHosts`: o Brave 1.x no Windows só lê
    essa chave e a `...\Chromium\...` (strings verificadas no `chrome.dll` 158.1.100.59), e não a
    `BraveSoftware\...`, usada na primeira versão do script.
- **Ferramentas da extensão:**
  - TypeScript 5.9.3 em vez do 7.x (versão madura); `@types/chrome` 0.3.7 (publicado há um mês);
  - sem bundler: módulos ES nativos no service worker.

## Etapa 2.5 — Rotinas semanais (pedido do usuário em 2026-11-28)

Pedido: "antes de irmos para a etapa 3 do Brave, criar rotinas, por exemplo: quinta e sexta das 9
às 18 vai bloquear esses itens do perfil". Antecipa o agendamento semanal da Etapa 5 (registrado
em `CLAUDE.md`, seções 6 e 9).

| Item | Status | Evidência |
|---|---|---|
| Rotina por perfil: dias + início/fim em hora local; várias por perfil; ativar/desativar/editar/excluir | ✅ código / ⏳ manual R.1, R.9, R.13 | `ScheduleServiceTests`, `Schedules_round_trip_and_are_deleted_with_their_profile` |
| Ocorrências: início inclusivo, fim exclusivo, só nos dias marcados, cruzando a meia-noite | ✅ código / ⏳ manual R.2, R.3, R.11 | `ScheduleTests` |
| Horário de verão (lacuna e ambiguidade) | ✅ | `Start_inside_the_spring_forward_gap_*`, `Fall_back_uses_real_elapsed_time_*` (fuso de teste) |
| Rotina inicia e termina sozinha; abrir no meio bloqueia o restante | ✅ código / ⏳ manual R.2–R.4, R.6 | `Routine_blocks_from_start_until_end_*`, `Opening_the_app_during_a_routine_*`; smoke test real |
| Uma sessão por ocorrência: encerrar antes do fim não recomeça (nem após reiniciar) | ✅ código / ⏳ manual R.7 | `Ending_a_routine_early_*`, `Routine_ended_early_stays_ended_after_restart`, `Scheduled_session_keeps_its_occurrence_*` |
| Reinício restaura sem duplicar nem reiniciar | ✅ código / ⏳ manual R.5, R.14 | `Restart_restores_the_routine_session_*`; smoke test real (mesmo ID de sessão após reabrir) |
| Sobreposição: sessão manual → rotina assume ao terminar; perfis diferentes combinam; rotinas encostadas sem intervalo | ✅ código / ⏳ manual R.8 | `Manual_session_running_when_routine_starts_*`, `Routines_of_different_profiles_combine_blocks`, `Back_to_back_routines_*` |
| Nível de desbloqueio do perfil vale para a rotina; Rigoroso bloqueia editar/desativar/excluir rotinas | ✅ código / ⏳ manual R.10 | `Early_end_respects_the_profile_unlock_level`, `Strict_session_blocks_weakening_routines_*` |
| Migração SQLite v2 preserva dados da v1 | ✅ | `Version_1_database_is_upgraded_keeping_data`; smoke test ("Migração 2 aplicada") |
| UI: seção Rotinas, diálogo com atalhos de dias, cartão "Rotina · termina às" | ✅ código / ⏳ manual | Capturas do smoke test (painel e diálogo renderizados) |
| Aceite manual (roteiro R.1–R.14) | ✅ aprovado pelo usuário (sem detalhamento por item) | Usuário, 2026-11-28: "perfeito, pode commitar" |

### Comandos executados e resultados reais (2026-11-28)

```text
dotnet build                     → 0 avisos, 0 erros
dotnet test                      → UnitTests: 175/175 (antes 145) · IntegrationTests: 28/28 (antes 25), ~13 s
smoke test (FOCUSGUARD_DATA_DIR isolado, banco semeado com programa + 3 rotinas)
                                 → "Migração 2 aplicada: Rotinas semanais"; ao abrir dentro da rotina:
                                   "Rotina … iniciou a sessão … até 12:21Z"; cartão "Rotina · termina às 09:21";
                                   reabrir restaurou a MESMA sessão (sem nova "Rotina iniciou");
                                   diálogo "Nova rotina" aberto via UI Automation e renderizado
```

Problemas encontrados e corrigidos:
- Teste de rotinas encostadas avançava o relógio direto para 12:00 (o runner nunca via a rotina
  9–12, comportamento correto, igual a abrir o app ao meio-dia); o teste passou a avançar em etapas.
- Status das rotinas truncado em 1200 px → linhas compactas com quebra.

### Decisões (Etapa 2.5)

- Rotina = sessão com origem (`ScheduleOrigin`: rotina + início da ocorrência), reaproveitando
  motor, snapshot, níveis de desbloqueio e restauração. Sem nível próprio: usa o do perfil.
- Horários em hora local (minutos inteiros), ocorrências em UTC via `TimeProvider.LocalTimeZone`.
  Lacuna do horário de verão → primeiro minuto válido; ambiguidade → primeira ocorrência.
- Fim menor que início = termina no dia seguinte; a ocorrência pertence ao dia em que começa.
  Início igual ao fim é recusado (rotina de 24 h não é suportada).
- `FocusSession.MaxSessionDuration` = 25 h (rotina de quase 24 h pode ganhar 1 h no horário de
  verão); temporizador manual segue limitado a 24 h.
- Encerrar uma rotina antes do fim vale para aquela ocorrência inteira; a próxima ocorrência
  bloqueia normalmente.
- Sessão manual ativa no início da rotina tem prioridade; a rotina cobre o restante quando ela
  terminar. Início manual durante a rotina do mesmo perfil é recusado ("já tem sessão ativa").
- Com sessão rigorosa do perfil: criar rotina permitido; editar/desativar/excluir recusados no
  serviço. Sem sessão rigorosa, mudanças valem para as próximas ocorrências.
- `ScheduleRunner` verifica no máximo a cada 1 min (sem polling de alta frequência) e reavalia em
  mudanças de rotinas/perfis e no fim de sessões.
- Perfil sem programas: a rotina é ignorada (registrado uma vez no log), sem erro.

## Etapa 2 — Checklist

| Item | Status | Evidência |
|---|---|---|
| SQLite com migrações versionadas (`PRAGMA user_version`), transações, parâmetros | ✅ | `SqliteRepositoryTests` |
| Recuperação de banco ilegível (backup + novo) e recusa de esquema mais novo | ✅ código / ⏳ manual 2.21 | `Corrupted_file_is_reported_...`, `Database_from_newer_version_...` |
| Perfis: CRUD, nomes únicos, três perfis padrão, regras independentes | ✅ código / ⏳ manual 2.1–2.6 | `ProfileServiceTests`, `New_database_gets_latest_schema...` |
| Sessões persistentes e restauradas sem reiniciar a duração | ✅ código / ⏳ manual 2.7–2.9 | `Restart_restores_session_without_resetting_duration`, `Focus_service_restores_session_from_sqlite_after_restart` |
| Sessões simultâneas (uma por perfil), união de regras, expiração independente | ✅ código / ⏳ manual 2.18 | `Overlapping_sessions_*`, `Ending_one_session_keeps_rules_*`, `Each_session_expires_independently` |
| Níveis de desbloqueio validados no serviço (Normal, Moderado, Difícil, Protegido, Rigoroso) | ✅ código / ⏳ manual 2.10–2.17 | `FocusServiceTests` (um teste por nível + bloqueio de tentativas) |
| Senha só como hash PBKDF2-SHA256 (600k, salt 16 B, tempo constante) | ✅ | `UnlockPolicyTests` |
| Edição não enfraquece sessão (snapshot); Rigoroso bloqueia remoção/redução/exclusão | ✅ código / ⏳ manual 2.15, 2.19 | `Strict_session_blocks_weakening_edits_*`, `Editing_profile_during_non_strict_session_*` |
| Seleção de programas em execução (sem protegidos/duplicados) | ✅ código / ⏳ manual 2.5 | `Running_applications_exclude_*`, `Lists_running_applications_with_paths` |
| Log local com rotação | ✅ código / ⏳ manual 2.20 | `FileLoggerProviderTests` |
| Proteção de relógio: atrasar não prolonga além da duração; adiantar requer admin (documentado) | ✅ | `Clock_moved_before_start_never_extends_*` |
| Sair só sem sessão acima de Normal; logoff nunca bloqueado | ✅ código / ⏳ manual 2.15, 2.17 | `App.RequestExit` (sem teste automatizado de UI) |
| UI: perfis, nível, sessões ativas, diálogos de desbloqueio | ✅ código / ⏳ manual | smoke test: janela renderiza (3 colunas), banco e log criados, 2ª instância sai |
| Aceite manual (roteiro 2.1–2.21) | ✅ | Usuário, 2026-11-28: "funcionou tudo" |

## Etapa 2 — Comandos executados e resultados reais (2026-11-27)

```text
dotnet build                     → 0 avisos, 0 erros (TreatWarningsAsErrors + latest-recommended)
dotnet test                      → UnitTests: 145/145 aprovados (~40 ms)
                                   IntegrationTests: 25/25 aprovados (~13 s)
smoke test (script local, FOCUSGUARD_DATA_DIR isolado)
                                 → janela "FocusGuard" com perfis Trabalho/Estudos/Hora de dormir;
                                   focusguard.db (+WAL) e logs\focusguard.log criados
                                   ("Migração 1 aplicada"); segunda execução sai (instância única)
```

Problemas encontrados e corrigidos na Etapa 2:
- `_ =` dentro de lambda cujo parâmetro se chamava `_` (atribuía ao parâmetro) → callback do
  `EnumWindows` reescrito.
- CA1309 em comparação de nomes → `OrdinalIgnoreCase`.
- Teste que dependia de distinguir relógio de parede de timer monotônico removido: o
  `FakeTimeProvider` dispara timers ao mudar a hora, então o teste não provava o que dizia.

## Decisões registradas

- **net9.0 em vez de net10.0** (decisão do usuário, 2026-11-26). TFM em `Directory.Build.props`.
- Pacotes fixados (CPM): CommunityToolkit.Mvvm 8.4.2, Hardcodet.NotifyIcon.Wpf 2.0.1,
  Microsoft.Extensions.* 10.0.15, System.Management 10.0.15, **Microsoft.Data.Sqlite 10.0.15**
  (alvo net8.0+), Microsoft.Extensions.TimeProvider.Testing 10.11.1, xunit 2.9.3,
  xunit.runner.visualstudio 3.1.5, Microsoft.NET.Test.Sdk 18.12.0.
- Dados em `%LOCALAPPDATA%\FocusGuard` (substituível por `FOCUSGUARD_DATA_DIR`).
- Política de desbloqueio armazenada no próprio perfil (`unlock_level`, `password_hash`), sem
  tabela separada; a sessão guarda uma cópia.
- Uma sessão ativa por perfil; perfis diferentes podem ter sessões simultâneas.
- Durante sessão: adicionar programas e renomear é permitido (vale para a próxima sessão); com
  sessão Rigorosa, remover programas, mudar o nível e excluir o perfil são recusados.
  Exclusão de perfil com qualquer sessão ativa é recusada.
- Moderado: 60 s de espera a partir do pedido; 5 min para confirmar depois.
- Difícil: texto de 300 caracteres (31 símbolos sem ambiguidade, espaço a cada 5), novo a cada
  pedido; colar bloqueado na UI (atrito; a validação real é no serviço).
- Protegido: 5 senhas erradas → 60 s de bloqueio. Senha mínima: 6 caracteres.
- Dados ilegíveis tratados de forma conservadora: nível desconhecido ou hash corrompido → Rigoroso.
- Sair pela bandeja (até a Etapa 3): permitido sem sessão ou só com sessões Normais. Desde a Etapa 4,
  "Fechar o painel" é sempre permitido (o bloqueio é do serviço). Logoff/desligamento sempre permitido.
- Repositórios síncronos; operações lentas na UI (hash de senha, listar processos) em `Task.Run`.
- Log próprio (sem Serilog): 1 MB por arquivo, 5 antigos.
- Recuperação de emergência documentada no README: um administrador para o serviço
  (`Stop-Service FocusGuard`).
- O serviço inicia com o Windows (Etapa 4); o painel ainda não (Etapa 6, configurável).

## Limitações conhecidas / pendências

- Com o serviço parado (só um administrador consegue parar) não há bloqueio nem rotinas; ao
  iniciar, as sessões são retomadas. Uma rotina inteira com o serviço parado não gera sessão depois.
- O painel não inicia com o Windows (Etapa 6); notificações só aparecem com ele aberto.
- O serviço bloqueia o executável em qualquer sessão de usuário do computador.
- Latência de detecção em modo console (sem admin): ~1–2 s (`WITHIN 1`); como serviço, espera-se
  `Win32_ProcessStartTrace` (validação manual 4.15).
- Processos filhos/launchers que sobrevivem ao principal não são tratados.
- `.url` (jogos Steam) e apps MS Store/AUMID não suportados (Etapa 5).
- Alterar o relógio do Windows (requer admin) pode encerrar sessões antes; atrasar não prolonga
  além da duração. Desafios Moderado/Difícil e contagem de senhas erradas ficam em memória
  (reabrir o app reinicia a espera — lado mais restritivo).
- Atividade recente do painel não é persistida (somente o log em arquivo).
- Ícone da bandeja, notificações e diálogos dependem de validação manual.
- **Sites, como contornar (documentado):** outro navegador, outro perfil do Brave, janela anônima
  sem permissão para a extensão ou desativar a extensão contornam o bloqueio de sites.
- **Sites, alcance:** só a navegação principal (iframes de terceiros não são bloqueados). Com o app
  fechado, a extensão aplica só as regras já recebidas (sem sessões ou rotinas novas).
- **Extensão:** sem ícone próprio (o Brave mostra o padrão). A instalação é manual, por
  `brave://extensions` (empacotamento na Etapa 6).
- **Página de bloqueio:** fica acessível a sites (`web_accessible_resources`), o que é necessário
  para o redirect. Um site poderia detectar que a extensão está instalada.

## Próximos passos

1. Serviço já instalado (2026-11-29).
2. **Usuário:** executar o roteiro 4.3–4.16 (inclui reiniciar o Windows) e relatar resultados.
3. **Usuário:** autorizar o commit (e o push) da Etapa 4.
4. **Usuário (opcional):** instalar o SDK .NET 10 para migrar o TFM.
5. Após validação: Etapa 5 — modos avançados (permanente, Pomodoro, limites diários, apps MS
   Store, estatísticas). A semântica do limite diário precisa ser definida com o usuário antes.
