# Progresso do FocusGuard

> Ponto de retomada para novas sessões. Leia também `CLAUDE.md` (especificação) e
> `docs/ARCHITECTURE.md`.

## Situação atual

- **Etapa autorizada:** 3 — Extensão Brave (usuário, 2026-11-28: "pode commitar e vamos dar
  continuidade").
- **Etapa 2.5 (rotinas):** aprovada pelo usuário ("perfeito") e commitada com autorização. O
  usuário não detalhou a execução do roteiro R.1–R.14; resultados manuais não foram informados.
- **Etapa 2:** concluída; validada manualmente pelo usuário em 2026-11-28 ("funcionou tudo").
- **Git:** Etapa 1 `b6c8c14`; Etapa 2 `afebabc`; Etapa 2.5 commitada (autorizados).
- **GitHub:** o usuário autorizou criar um repositório caso não houvesse Git; o repositório Git
  local já existia, então nada foi publicado. O GitHub CLI (`gh`) não está instalado. Pendente:
  decisão do usuário sobre o remoto.
- **Última atualização:** 2026-11-28.

## Ambiente verificado

| Item | Valor |
|---|---|
| SO | Windows 10 Education 10.0.19045, x64 |
| .NET SDK | 9.0.315 (runtimes 8.0.28 e 9.0.17, incl. WindowsDesktop). **SDK 10 ausente.** |
| Git | 2.54.0, branch `main` |
| GitHub CLI | não instalado |
| NuGet | nuget.org acessível |

## Etapa 1 — Protótipo funcional de programas ✅

Concluída e validada manualmente pelo usuário em 2026-11-27 ("testes manuais feitos"; não detalhou
falhas nem o teste com a Steam S.1–S.3). Commit `b6c8c14`.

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
- Sair pela bandeja: permitido sem sessão ou só com sessões Normais (com confirmação); acima de
  Normal, recusado (sair suspenderia o bloqueio). Logoff/desligamento sempre permitido.
- Repositórios síncronos; operações lentas na UI (hash de senha, listar processos) em `Task.Run`.
- Log próprio (sem Serilog): 1 MB por arquivo, 5 antigos.
- Recuperação de emergência documentada no README (Gerenciador de Tarefas; renomear o banco).
- Sem inicialização automática com o Windows nesta etapa: o usuário reabre o app após reiniciar
  (inicialização automática/serviço nas Etapas 4/6).

## Limitações conhecidas / pendências

- Enquanto o FocusGuard está fechado não há bloqueio e rotinas não começam; a sessão é retomada ao
  reabrir (Etapa 4). Uma rotina inteira com o app fechado não gera sessão depois.
- Não inicia com o Windows (Etapas 4/6).
- Latência de detecção sem admin: ~1–2 s (`WITHIN 1`).
- Processos filhos/launchers que sobrevivem ao principal não são tratados.
- `.url` (jogos Steam) e apps MS Store/AUMID não suportados (Etapa 5).
- Alterar o relógio do Windows (requer admin) pode encerrar sessões antes; atrasar não prolonga
  além da duração. Desafios Moderado/Difícil e contagem de senhas erradas ficam em memória
  (reabrir o app reinicia a espera — lado mais restritivo).
- Atividade recente do painel não é persistida (somente o log em arquivo).
- Ícone da bandeja, notificações e diálogos dependem de validação manual.

## Próximos passos

1. **Usuário:** executar `docs/MANUAL_TESTS.md` seção Etapa 2.5 (R.1–R.14) e relatar resultados.
2. **Usuário:** autorizar o commit da Etapa 2.5 e decidir sobre o GitHub (instalar `gh` e criar o
   repositório, ou criar o repositório vazio pelo site e informar a URL para `git remote add`).
3. **Usuário (opcional):** instalar o SDK .NET 10 para migrar o TFM.
4. Após validação: Etapa 3 — extensão Brave (Manifest V3, DNR, página de bloqueio), NativeHost e
   contrato local com o motor; migração SQLite v3 com `website_rules` (sites também valerão nas
   rotinas, pois elas usam o snapshot do perfil).
