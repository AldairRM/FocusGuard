# Progresso do FocusGuard

> Ponto de retomada para novas sessões. Leia também `CLAUDE.md` (especificação) e
> `docs/ARCHITECTURE.md`.

## Situação atual

- **Etapa autorizada:** 1 — Protótipo funcional de programas.
- **Status:** implementada e com testes automatizados aprovados.
  **Aguardando validação manual do usuário** (`docs/MANUAL_TESTS.md`) antes de iniciar a Etapa 2.
- **Última atualização:** 2026-11-26.

## Ambiente verificado (2026-11-26)

| Item | Valor |
|---|---|
| SO | Windows 10 Education 10.0.19045, x64 |
| .NET SDK | 9.0.315 (runtimes 8.0.28 e 9.0.17, incl. WindowsDesktop). **SDK 10 ausente.** |
| Git | 2.54.0 — repositório inicializado (`main`), **sem commits** (aguardando autorização) |
| NuGet | nuget.org acessível |

## Etapa 1 — Checklist

| Item | Status | Evidência |
|---|---|---|
| Solution, projetos mínimos, README, .gitignore, .editorconfig | ✅ | `FocusGuard.sln` com 7 projetos |
| Domain: caminho normalizado, regras, sessão com snapshot, executáveis protegidos | ✅ | testes unitários |
| Motor desacoplado (`BlockingEngine`) com `TimeProvider`, processos existentes e novos | ✅ | testes unitários + ponta a ponta |
| Monitor WMI (trace → instance creation) com fallback de varredura justificado | ✅ | `WmiProcessMonitorTests`, `Unexpected_monitor_error_...` |
| Encerrar só executável com identidade confirmada no mesmo handle | ✅ | `WindowsProcessControllerTests` |
| Cadastro `.exe`/`.lnk` (seleção e arrastar), listar, remover antes da sessão | ✅ código / ⏳ manual | `RuleRegistrationServiceTests`, `WindowsExecutableResolverTests` |
| Temporizador configurável (1–1440 min, padrão 5), contador, estado | ✅ código / ⏳ manual | `FocusServiceTests`, `FocusSessionTests` |
| WPF MVVM, bandeja, fechar = ocultar, reabrir pelo ícone, instância única | ✅ código / ⏳ manual | smoke test: janela renderiza; 2ª instância sai |
| Notificação ao bloquear e ao expirar | ✅ código / ⏳ manual | — |
| Aviso de que sair encerra a proteção (UI e docs) | ✅ | banner na janela, confirmação ao sair, README |
| Testes unitários (caminho, expiração, motor com fakes) | ✅ | 89 aprovados |
| Testes de integração (WMI, Win32, COM, ponta a ponta com processo descartável) | ✅ | 11 aprovados |
| Aceite manual (roteiro `MANUAL_TESTS.md` 1.1–1.17) | ✅ | usuário informou "testes manuais feitos" (2026-11-27), sem falhas relatadas |
| Teste com Steam (S.1–S.3) | ❔ não detalhado pelo usuário | — |

## Comandos executados e resultados reais

```text
dotnet build                     → 0 avisos, 0 erros (TreatWarningsAsErrors + AnalysisLevel latest-recommended)
dotnet test                      → UnitTests: 89/89 aprovados (~30 ms)
                                   IntegrationTests: 11/11 aprovados (~12 s)
smoke test (script local)        → FocusGuard.exe abre janela "FocusGuard" (estado Inativo);
                                   segunda execução encerra em < 5 s (instância única)
```

O teste ponta a ponta `BlockingEngineEndToEndTests` usa WMI e Win32 reais: o processo descartável
já aberto foi encerrado no início da sessão, uma nova instância foi encerrada, e após a expiração
(8 s) uma nova instância permaneceu aberta.

Problemas encontrados e corrigidos durante a implementação:
- `WqlEventQuery(string)` interpretava a consulta como nome de classe ("Parâmetro inválido") →
  trocado por `EventQuery`. Detectado pelos testes de integração.
- Exceção inesperada do monitor deixaria a sessão inconsistente → o motor agora cai para varredura
  em qualquer falha de `monitor.Start()` (teste `Unexpected_monitor_error_still_starts_session_with_polling`).
- Possível deadlock entre `monitor.Stop()` e handler que detecta expiração → handler antecipa o
  timer de expiração em vez de encerrar a sessão diretamente.

## Decisões registradas

- **net9.0 em vez de net10.0** (decisão do usuário, 2026-11-26): SDK 10 não instalado. TFM
  centralizado em `Directory.Build.props` (`FocusGuardTfm`). Para migrar: `winget install
  Microsoft.DotNet.SDK.10`, trocar para `net10.0`, `dotnet build && dotnet test`.
- Pacotes fixados (Central Package Management): CommunityToolkit.Mvvm 8.4.2,
  Hardcodet.NotifyIcon.Wpf 2.0.1, Microsoft.Extensions.* 10.0.15, System.Management 10.0.15,
  Microsoft.Extensions.TimeProvider.Testing 10.11.1, xunit 2.9.3, xunit.runner.visualstudio 3.1.5,
  Microsoft.NET.Test.Sdk 18.12.0.
- Monitor WMI ligado só durante sessões; reconciliação 30 s; fallback de varredura 3 s.
- Sem elevação (`asInvoker`). Processos elevados não são encerrados; o usuário é avisado uma vez.
- Lista de regras travada durante a sessão; snapshot no motor.
- Nível de desbloqueio da Etapa 1: **Normal** (encerramento imediato). Demais níveis na Etapa 2.
- Executável do desktop chama-se `FocusGuard.exe`.
- Ícones gerados por `tools/generate-icons.ps1` (azul = inativo, vermelho com cadeado = ativo).

## Limitações conhecidas / pendências

- Sem persistência: regras e sessão se perdem ao sair (Etapa 2).
- Sair do app encerra a proteção (Etapa 4: Windows Service).
- Latência de detecção sem admin: ~1–2 s (`WITHIN 1`).
- Processos filhos/launchers: só o executável cadastrado é encerrado; filhos que sobreviverem não
  são tratados ainda (avaliar encerramento de árvore com cuidado na Etapa 2/5).
- `.url` (jogos Steam) e apps MS Store/AUMID não suportados (Etapa 5).
- Log em arquivo com rotação ainda não implementado (apenas `ILogger` → Debug).
- Proteção contra alteração do relógio: o timer de expiração é monotônico; se o relógio de parede
  for adiantado, a reconciliação (30 s) encerra a sessão pelo horário de parede. Sem persistência,
  não há como detectar manipulação entre execuções (Etapa 2).
- Ícone da bandeja e notificações dependem de validação manual (não há teste automatizado de UI).

## Próximos passos

1. **Usuário:** executar `docs/MANUAL_TESTS.md` (1.1–1.17) e, se OK, S.1–S.3 com a Steam; relatar
   resultados.
2. **Usuário (opcional):** instalar o SDK .NET 10 para migrar o TFM.
3. **Usuário:** autorizar o primeiro commit Git, se desejar.
4. Após validação: Etapa 2 — SQLite (migrações), CRUD de perfis/regras, sessões persistentes e
   restauradas após reinício, níveis de desbloqueio validados no motor, seleção de processos em
   execução, log local com rotação.
