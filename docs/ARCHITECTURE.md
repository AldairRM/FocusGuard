# Arquitetura do FocusGuard

## Camadas (dependências apontam para dentro)

```text
Desktop (WPF) ──► Infrastructure (Windows) ──► Application ──► Domain
      └──────────────────────────────────────►  (FocusService)
```

| Projeto | Responsabilidade | Depende de |
|---|---|---|
| `FocusGuard.Domain` (`net9.0`) | Regras puras: `ExecutablePath`, `ApplicationRule`, `ApplicationRuleSet`, `ProtectedExecutables`, `FocusSession`. Sem WPF, SQLite ou APIs do Windows. | — |
| `FocusGuard.Application` (`net9.0`) | `BlockingEngine`, `FocusService`, `RuleRegistrationService`; portas `IProcessMonitor`, `IProcessController`, `IExecutableResolver`. | Domain, Logging.Abstractions |
| `FocusGuard.Infrastructure` (`net9.0-windows`) | `WmiProcessMonitor`, `WindowsProcessController` (Win32), `WindowsExecutableResolver` (COM ShellLink); `AddFocusGuardEngine()` para DI. | Application, System.Management |
| `FocusGuard.Desktop` (`net9.0-windows`, WPF) | View models (CommunityToolkit.Mvvm), janela, bandeja (Hardcodet.NotifyIcon.Wpf), instância única. | Infrastructure |

O motor (`BlockingEngine` + `FocusService`) não conhece a UI: na Etapa 1 roda no processo desktop;
na Etapa 4 a mesma composição (`AddFocusGuardEngine`) será hospedada no Worker (Windows Service) e o
desktop passará a falar com ele via Named Pipes.

## Fluxo de bloqueio (Etapa 1)

1. `FocusService.StartTimerSession(duração)` cria `FocusSession` com **snapshot** das regras
   (UTC, imutável) e chama `BlockingEngine.Start`.
2. O motor:
   - inicia o `IProcessMonitor` (só durante sessões);
   - agenda timer de expiração e timer de reconciliação via `TimeProvider` (testável);
   - faz uma varredura imediata para encerrar programas **já abertos**.
3. Para cada processo novo (evento) ou encontrado na varredura:
   - pré-filtro barato pelo nome do arquivo (`IsCandidateName`);
   - obtém o caminho completo (do evento ou `QueryFullProcessImageName`);
   - sem caminho confiável → **ignora** (nunca encerra processo não identificado);
   - caminho idêntico a uma regra → `IProcessController.TryTerminate(pid, caminhoEsperado)`.
4. `WindowsProcessController.TryTerminate` abre **um** handle (`PROCESS_TERMINATE |
   PROCESS_QUERY_LIMITED_INFORMATION`), confirma o caminho **nesse handle** e só então chama
   `TerminateProcess`. Assim um PID reutilizado por outro programa nunca é encerrado.
5. Na expiração, o motor para o monitor, descarta timers e emite `SessionEnded(Expired)`.

### Fontes de eventos e fallback

| Fonte | Requer | Latência | Uso |
|---|---|---|---|
| `Win32_ProcessStartTrace` | Administrador | ~imediata (eventos do kernel) | Tentada primeiro; será a normal no Worker (LocalSystem). |
| `__InstanceCreationEvent WITHIN 1` | Nada | até ~1 s | Usada no protótipo sem elevação. |
| Varredura periódica (`Process.GetProcesses`) | Nada | 3 s | Fallback se o WMI falhar ao iniciar ou cair durante a sessão. |

Mesmo com WMI funcionando, há reconciliação a cada 30 s para pegar eventos perdidos.
Não há `Thread.Sleep` nem polling de alta frequência no motor.

### Concorrência

- `_gate` protege o estado; handlers de eventos e timers só usam esse lock.
- `_lifecycleGate` serializa `Start`/`Stop`. Parar o monitor acontece **fora** de `_gate` para não
  travar com um handler WMI em andamento.
- Quando um handler detecta expiração, ele antecipa o timer de expiração em vez de encerrar a sessão
  diretamente (evita reentrância/deadlock com `monitor.Stop()`).
- Eventos (`ProcessBlocked`, `SessionEnded`) são disparados fora do lock; a UI usa
  `Dispatcher.BeginInvoke`.

### Proteções

- `ProtectedExecutables`: recusa no cadastro executáveis essenciais (pasta do Windows, Explorer,
  Gerenciador de Tarefas, terminais, Narrador/Lupa/teclado virtual, Defender, `dotnet`, o próprio
  FocusGuard e a pasta de instalação dele).
- `WindowsProcessController` nunca encerra PID 0/4 nem o próprio processo.
- Falhas de acesso (processo elevado) são reportadas uma vez e o PID não é retentado na sessão.
- Atalhos são lidos com `IShellLinkW::GetPath` (sem `Resolve`, sem executar, argumentos ignorados).

## Decisões relevantes

| Decisão | Motivo |
|---|---|
| TFM `net9.0` centralizado (`FocusGuardTfm`) | SDK 10 ausente; usuário optou por começar em net9 e migrar depois. |
| Pacotes `Microsoft.Extensions.*`/`System.Management` 10.0.15 | Suportam net9 e já estão alinhados ao alvo net10. |
| Central Package Management (`Directory.Packages.props`) | Versões fixadas em um só lugar. |
| Identidade = caminho completo normalizado, sem distinção de caixa | Requisito: não bloquear só por nome. |
| Lista de regras travada durante a sessão | Edição não pode enfraquecer a sessão ativa (snapshot reforça isso no motor). |
| Monitor ativo só durante sessões | Sem custo de WMI quando inativo. |
| Hardcodet.NotifyIcon.Wpf 2.0.1 | Biblioteca indicada na especificação; suporta net8.0-windows+. |
| Sem arquivo de log na Etapa 1 | Logging via `ILogger` (Debug). Log local com rotação fica para a Etapa 2/4. |
