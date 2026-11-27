using FocusGuard.Application.Processes;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Sessions;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application.Blocking;

public sealed class BlockingEngineOptions
{
    /// <summary>Varredura de segurança enquanto o monitor de eventos funciona (captura eventos perdidos).</summary>
    public TimeSpan ReconciliationInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Varredura usada como fallback quando o monitor de eventos não está disponível.</summary>
    public TimeSpan FallbackPollingInterval { get; init; } = TimeSpan.FromSeconds(3);
}

public enum SessionEndReason
{
    Expired,
    EndedByUser,
}

public sealed class SessionEndedEventArgs(FocusSession session, SessionEndReason reason) : EventArgs
{
    public FocusSession Session { get; } = session;

    public SessionEndReason Reason { get; } = reason;
}

public sealed class ProcessBlockedEventArgs(ApplicationRule rule, int processId, TerminationResult result, DateTimeOffset occurredAt)
    : EventArgs
{
    public ApplicationRule Rule { get; } = rule;

    public int ProcessId { get; } = processId;

    /// <summary><see cref="TerminationResult.Terminated"/> ou a falha que impediu o encerramento.</summary>
    public TerminationResult Result { get; } = result;

    public DateTimeOffset OccurredAt { get; } = occurredAt;
}

/// <summary>
/// Motor de bloqueio de programas, independente de UI. Durante uma sessão: encerra processos já
/// abertos, reage a eventos de criação de processos, faz reconciliação periódica de baixa frequência
/// e encerra a sessão ao expirar. Só encerra processos cujo caminho coincide com uma regra.
/// </summary>
public sealed class BlockingEngine : IDisposable
{
    private readonly IProcessMonitor _monitor;
    private readonly IProcessController _controller;
    private readonly TimeProvider _time;
    private readonly ILogger<BlockingEngine> _logger;
    private readonly BlockingEngineOptions _options;

    // _lifecycleGate serializa Start/Stop; _gate protege o estado e é o único lock usado pelos handlers.
    // Parar o monitor acontece fora de _gate para não travar com um handler em andamento.
    private readonly Lock _lifecycleGate = new();
    private readonly Lock _gate = new();
    private readonly HashSet<int> _unkillableProcessIds = [];

    private FocusSession? _session;
    private ITimer? _expiryTimer;
    private ITimer? _reconciliationTimer;
    private bool _monitorHealthy;
    private bool _disposed;

    public BlockingEngine(
        IProcessMonitor monitor,
        IProcessController controller,
        TimeProvider time,
        ILogger<BlockingEngine> logger,
        BlockingEngineOptions? options = null)
    {
        _monitor = monitor;
        _controller = controller;
        _time = time;
        _logger = logger;
        _options = options ?? new BlockingEngineOptions();
    }

    public event EventHandler<ProcessBlockedEventArgs>? ProcessBlocked;

    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    public FocusSession? ActiveSession
    {
        get
        {
            lock (_gate)
            {
                return _session;
            }
        }
    }

    /// <summary>Verdadeiro quando o monitor de eventos falhou e o motor usa varredura periódica.</summary>
    public bool IsUsingFallbackPolling
    {
        get
        {
            lock (_gate)
            {
                return _session is not null && !_monitorHealthy;
            }
        }
    }

    public void Start(FocusSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var now = _time.GetUtcNow();
            if (session.IsExpiredAt(now))
            {
                throw new InvalidOperationException("A sessão já expirou.");
            }

            lock (_gate)
            {
                if (_session is not null)
                {
                    throw new InvalidOperationException("Já existe uma sessão ativa.");
                }

                _session = session;
                _unkillableProcessIds.Clear();
            }

            _monitor.ProcessStarted += OnProcessStarted;
            _monitor.Faulted += OnMonitorFaulted;

            bool healthy;
            try
            {
                _monitor.Start();
                healthy = true;
            }
#pragma warning disable CA1031 // Qualquer falha do monitor degrada para varredura: o bloqueio nunca deixa de iniciar.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                healthy = false;
                _logger.LogWarning(ex, "Monitor de processos indisponível; usando varredura a cada {Interval}.", _options.FallbackPollingInterval);
            }

            lock (_gate)
            {
                _monitorHealthy = healthy;
                var interval = healthy ? _options.ReconciliationInterval : _options.FallbackPollingInterval;
                _reconciliationTimer = _time.CreateTimer(_ => Reconcile(session.Id), null, interval, interval);
                _expiryTimer = _time.CreateTimer(_ => OnExpiryTimer(session.Id), null, session.RemainingAt(now), Timeout.InfiniteTimeSpan);
            }

            _logger.LogInformation(
                "Sessão {SessionId} iniciada: {RuleCount} programa(s), termina em {EndsAtUtc:O}.",
                session.Id, session.Rules.Rules.Count, session.EndsAtUtc);
        }

        // Processos que já estavam abertos ao iniciar a sessão.
        Reconcile(session.Id);
    }

    /// <summary>Encerra a sessão ativa a pedido do usuário. Retorna falso se não havia sessão.</summary>
    public bool Stop() => EndSession(expectedSessionId: null, SessionEndReason.EndedByUser);

    private bool EndSession(Guid? expectedSessionId, SessionEndReason reason)
    {
        FocusSession ended;
        lock (_lifecycleGate)
        {
            ITimer? expiryTimer;
            ITimer? reconciliationTimer;
            lock (_gate)
            {
                if (_session is null || (expectedSessionId is not null && _session.Id != expectedSessionId))
                {
                    return false;
                }

                ended = _session;
                _session = null;
                _unkillableProcessIds.Clear();
                expiryTimer = _expiryTimer;
                reconciliationTimer = _reconciliationTimer;
                _expiryTimer = null;
                _reconciliationTimer = null;
            }

            expiryTimer?.Dispose();
            reconciliationTimer?.Dispose();
            _monitor.ProcessStarted -= OnProcessStarted;
            _monitor.Faulted -= OnMonitorFaulted;
            _monitor.Stop();

            _logger.LogInformation("Sessão {SessionId} encerrada ({Reason}).", ended.Id, reason);
        }

        SessionEnded?.Invoke(this, new SessionEndedEventArgs(ended, reason));
        return true;
    }

    private void OnExpiryTimer(Guid sessionId)
    {
        TimeSpan remaining;
        lock (_gate)
        {
            if (_session is null || _session.Id != sessionId)
            {
                return;
            }

            remaining = _session.RemainingAt(_time.GetUtcNow());
            if (remaining > TimeSpan.Zero)
            {
                // O relógio de parede andou para trás em relação ao timer monotônico: reagenda.
                _expiryTimer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        EndSession(sessionId, SessionEndReason.Expired);
    }

    private void OnMonitorFaulted(object? sender, ProcessMonitorFaultedEventArgs e)
    {
        lock (_gate)
        {
            if (_session is null || !_monitorHealthy)
            {
                return;
            }

            _monitorHealthy = false;
            _reconciliationTimer?.Change(_options.FallbackPollingInterval, _options.FallbackPollingInterval);
        }

        _logger.LogWarning(e.Error, "Monitor de processos falhou; usando varredura a cada {Interval}.", _options.FallbackPollingInterval);
    }

    private void OnProcessStarted(object? sender, ProcessStartedEventArgs e)
    {
        List<ProcessBlockedEventArgs> blocked = [];
        ITimer? expiryToFire = null;

        lock (_gate)
        {
            var session = _session;
            if (session is null)
            {
                return;
            }

            // Um PID novo invalida o histórico de falhas de um processo antigo com o mesmo PID.
            _unkillableProcessIds.Remove(e.ProcessId);

            if (session.IsExpiredAt(_time.GetUtcNow()))
            {
                expiryToFire = _expiryTimer;
            }
            else
            {
                var hasName = !string.IsNullOrWhiteSpace(e.ProcessName);
                if (!hasName || session.Rules.IsCandidateName(e.ProcessName))
                {
                    var path = e.ExecutablePath ?? _controller.TryGetExecutablePath(e.ProcessId);
                    TryBlock(session, e.ProcessId, path, blocked);
                }
            }
        }

        FireNow(expiryToFire);
        Raise(blocked);
    }

    private void Reconcile(Guid sessionId)
    {
        List<ProcessBlockedEventArgs> blocked = [];
        ITimer? expiryToFire = null;

        lock (_gate)
        {
            var session = _session;
            if (session is null || session.Id != sessionId)
            {
                return;
            }

            if (session.IsExpiredAt(_time.GetUtcNow()))
            {
                // Relógio de parede adiantado em relação ao timer monotônico.
                expiryToFire = _expiryTimer;
            }
            else
            {
                IReadOnlyList<RunningProcess> processes;
                try
                {
                    processes = _controller.GetRunningProcesses();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    _logger.LogWarning(ex, "Falha ao listar processos na reconciliação.");
                    return;
                }

                foreach (var process in processes)
                {
                    if (_unkillableProcessIds.Contains(process.ProcessId) || !session.Rules.IsCandidateName(process.ProcessName))
                    {
                        continue;
                    }

                    TryBlock(session, process.ProcessId, _controller.TryGetExecutablePath(process.ProcessId), blocked);
                }
            }
        }

        FireNow(expiryToFire);
        Raise(blocked);
    }

    /// <summary>
    /// Antecipa o timer de expiração em vez de encerrar a sessão dentro do handler: o encerramento
    /// para o monitor, e fazer isso a partir de um callback do próprio monitor poderia travar.
    /// </summary>
    private static void FireNow(ITimer? expiryTimer)
    {
        try
        {
            expiryTimer?.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // A sessão já foi encerrada por outro caminho.
        }
    }

    // Chamado sob _gate.
    private void TryBlock(FocusSession session, int processId, string? executablePath, List<ProcessBlockedEventArgs> blocked)
    {
        if (executablePath is null)
        {
            // Sem caminho confiável não há identidade confirmada: nunca encerrar.
            _logger.LogDebug("Processo {ProcessId} ignorado: caminho do executável indisponível.", processId);
            return;
        }

        var rule = session.Rules.Match(executablePath);
        if (rule is null || _unkillableProcessIds.Contains(processId))
        {
            return;
        }

        var result = _controller.TryTerminate(processId, rule.ExecutablePath.Value);
        switch (result)
        {
            case TerminationResult.Terminated:
                _logger.LogInformation("Processo {ProcessId} ({Rule}) encerrado.", processId, rule.DisplayName);
                blocked.Add(new ProcessBlockedEventArgs(rule, processId, result, _time.GetUtcNow()));
                break;

            case TerminationResult.AccessDenied:
            case TerminationResult.Failed:
            case TerminationResult.Protected:
                // Não insistir: evita laço de tentativas contra um processo que não podemos encerrar.
                _unkillableProcessIds.Add(processId);
                _logger.LogWarning("Não foi possível encerrar o processo {ProcessId} ({Rule}): {Result}.", processId, rule.DisplayName, result);
                blocked.Add(new ProcessBlockedEventArgs(rule, processId, result, _time.GetUtcNow()));
                break;

            case TerminationResult.NotFound:
            case TerminationResult.IdentityMismatch:
                _logger.LogDebug("Processo {ProcessId} não encerrado: {Result}.", processId, result);
                break;
        }
    }

    private void Raise(List<ProcessBlockedEventArgs> blocked)
    {
        foreach (var args in blocked)
        {
            ProcessBlocked?.Invoke(this, args);
        }
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        // Encerramento do aplicativo: libera recursos sem notificar como fim de sessão pelo usuário.
        SessionEnded = null;
        EndSession(expectedSessionId: null, SessionEndReason.EndedByUser);
    }
}
