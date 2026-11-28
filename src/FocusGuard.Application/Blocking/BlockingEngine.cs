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
    Expired = 0,
    EndedByUser = 1,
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
/// Motor de bloqueio de programas, independente de UI. Mantém várias sessões simultâneas e bloqueia
/// a união das suas regras: encerrar uma sessão não libera programas ainda exigidos por outra.
/// Encerra processos já abertos, reage a eventos de criação de processos, faz reconciliação
/// periódica de baixa frequência e encerra cada sessão ao expirar. Só encerra processos cujo
/// caminho coincide com uma regra.
/// </summary>
/// <remarks>
/// O encerramento antecipado é <c>internal</c>: só o <see cref="FocusService"/>, depois de validar o
/// nível de desbloqueio, pode chamá-lo.
/// </remarks>
public sealed class BlockingEngine : IDisposable
{
    private readonly IProcessMonitor _monitor;
    private readonly IProcessController _controller;
    private readonly TimeProvider _time;
    private readonly ILogger<BlockingEngine> _logger;
    private readonly BlockingEngineOptions _options;

    // _lifecycleGate serializa início/fim de sessões; _gate protege o estado e é o único lock usado
    // pelos handlers. Parar o monitor acontece fora de _gate para não travar com um handler em andamento.
    private readonly Lock _lifecycleGate = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ActiveSession> _sessions = [];
    private readonly HashSet<int> _unkillableProcessIds = [];

    private ApplicationRuleSet _rules = ApplicationRuleSet.Empty;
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

    /// <summary>Sessões ativas, ordenadas pelo fim.</summary>
    public IReadOnlyList<FocusSession> ActiveSessions
    {
        get
        {
            lock (_gate)
            {
                return [.. _sessions.Values.Select(s => s.Session).OrderBy(s => s.EndsAtUtc)];
            }
        }
    }

    public FocusSession? FindSession(Guid sessionId)
    {
        lock (_gate)
        {
            return _sessions.GetValueOrDefault(sessionId)?.Session;
        }
    }

    /// <summary>Verdadeiro quando o monitor de eventos falhou e o motor usa varredura periódica.</summary>
    public bool IsUsingFallbackPolling
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Count > 0 && !_monitorHealthy;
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

            bool first;
            var entry = new ActiveSession(session);
            lock (_gate)
            {
                if (_sessions.ContainsKey(session.Id))
                {
                    throw new InvalidOperationException("Essa sessão já está ativa.");
                }

                first = _sessions.Count == 0;
                if (first)
                {
                    _unkillableProcessIds.Clear();
                }

                _sessions.Add(session.Id, entry);
                RebuildRules();
            }

            if (first)
            {
                StartMonitoring();
            }

            lock (_gate)
            {
                entry.ExpiryTimer = _time.CreateTimer(_ => OnExpiryTimer(session.Id), null, session.RemainingAt(now), Timeout.InfiniteTimeSpan);
            }

            _logger.LogInformation(
                "Sessão {SessionId} ({Profile}) iniciada: {RuleCount} programa(s), nível {Level}, termina em {EndsAtUtc:O}.",
                session.Id, session.ProfileName, session.Rules.Rules.Count, session.UnlockPolicy.Level, session.EndsAtUtc);
        }

        // Processos que já estavam abertos ao iniciar a sessão.
        Reconcile();
    }

    // Chamado sob _lifecycleGate, fora de _gate.
    private void StartMonitoring()
    {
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
            _reconciliationTimer = _time.CreateTimer(_ => Reconcile(), null, interval, interval);
        }
    }

    /// <summary>
    /// Encerra uma sessão a pedido do usuário. Não valida o nível de desbloqueio: use
    /// <see cref="FocusService.TryEndSession"/>. Retorna falso se a sessão não estava ativa.
    /// </summary>
    internal bool End(Guid sessionId) => EndSession(sessionId, SessionEndReason.EndedByUser);

    private bool EndSession(Guid sessionId, SessionEndReason reason)
    {
        FocusSession ended;
        lock (_lifecycleGate)
        {
            ITimer? expiryTimer;
            ITimer? reconciliationTimer = null;
            bool last;
            lock (_gate)
            {
                if (!_sessions.Remove(sessionId, out var entry))
                {
                    return false;
                }

                ended = entry.Session;
                expiryTimer = entry.ExpiryTimer;
                entry.ExpiryTimer = null;
                RebuildRules();

                last = _sessions.Count == 0;
                if (last)
                {
                    reconciliationTimer = _reconciliationTimer;
                    _reconciliationTimer = null;
                    _unkillableProcessIds.Clear();
                }
            }

            expiryTimer?.Dispose();
            if (last)
            {
                reconciliationTimer?.Dispose();
                _monitor.ProcessStarted -= OnProcessStarted;
                _monitor.Faulted -= OnMonitorFaulted;
                _monitor.Stop();
            }

            _logger.LogInformation("Sessão {SessionId} ({Profile}) encerrada ({Reason}).", ended.Id, ended.ProfileName, reason);
        }

        SessionEnded?.Invoke(this, new SessionEndedEventArgs(ended, reason));
        return true;
    }

    private void OnExpiryTimer(Guid sessionId)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var entry))
            {
                return;
            }

            var remaining = entry.Session.RemainingAt(_time.GetUtcNow());
            if (remaining > TimeSpan.Zero)
            {
                // O relógio de parede andou para trás em relação ao timer monotônico: reagenda.
                entry.ExpiryTimer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        EndSession(sessionId, SessionEndReason.Expired);
    }

    private void OnMonitorFaulted(object? sender, ProcessMonitorFaultedEventArgs e)
    {
        lock (_gate)
        {
            if (_sessions.Count == 0 || !_monitorHealthy)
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
        List<ITimer> expiredTimers = [];

        lock (_gate)
        {
            // Um PID novo invalida o histórico de falhas de um processo antigo com o mesmo PID.
            _unkillableProcessIds.Remove(e.ProcessId);

            var rules = GetLiveRules(expiredTimers);
            if (!rules.IsEmpty)
            {
                var hasName = !string.IsNullOrWhiteSpace(e.ProcessName);
                if (!hasName || rules.IsCandidateName(e.ProcessName))
                {
                    var path = e.ExecutablePath ?? _controller.TryGetExecutablePath(e.ProcessId);
                    TryBlock(rules, e.ProcessId, path, blocked);
                }
            }
        }

        FireNow(expiredTimers);
        Raise(blocked);
    }

    private void Reconcile()
    {
        List<ProcessBlockedEventArgs> blocked = [];
        List<ITimer> expiredTimers = [];

        lock (_gate)
        {
            var rules = GetLiveRules(expiredTimers);
            if (!rules.IsEmpty)
            {
                IReadOnlyList<RunningProcess> processes;
                try
                {
                    processes = _controller.GetRunningProcesses();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    _logger.LogWarning(ex, "Falha ao listar processos na reconciliação.");
                    processes = [];
                }

                foreach (var process in processes)
                {
                    if (_unkillableProcessIds.Contains(process.ProcessId) || !rules.IsCandidateName(process.ProcessName))
                    {
                        continue;
                    }

                    TryBlock(rules, process.ProcessId, _controller.TryGetExecutablePath(process.ProcessId), blocked);
                }
            }
        }

        FireNow(expiredTimers);
        Raise(blocked);
    }

    /// <summary>
    /// Regras das sessões ainda vigentes. Sessões já expiradas pelo relógio de parede (relógio
    /// adiantado, retorno de suspensão) não contam, e seus timers são coletados para disparo imediato.
    /// Chamado sob _gate.
    /// </summary>
    private ApplicationRuleSet GetLiveRules(List<ITimer> expiredTimers)
    {
        var now = _time.GetUtcNow();
        List<ActiveSession>? live = null;
        foreach (var entry in _sessions.Values)
        {
            if (entry.Session.IsExpiredAt(now))
            {
                live ??= [.. _sessions.Values];
                live.Remove(entry);
                if (entry.ExpiryTimer is not null)
                {
                    expiredTimers.Add(entry.ExpiryTimer);
                }
            }
        }

        return live is null
            ? _rules
            : new ApplicationRuleSet(live.SelectMany(s => s.Session.Rules.Rules));
    }

    // Chamado sob _gate.
    private void RebuildRules() =>
        _rules = _sessions.Count == 0
            ? ApplicationRuleSet.Empty
            : new ApplicationRuleSet(_sessions.Values.OrderBy(s => s.Session.StartedAtUtc).SelectMany(s => s.Session.Rules.Rules));

    /// <summary>
    /// Antecipa timers de expiração em vez de encerrar sessões dentro do handler: o encerramento
    /// pode parar o monitor, e fazer isso a partir de um callback do próprio monitor poderia travar.
    /// </summary>
    private static void FireNow(List<ITimer> expiryTimers)
    {
        foreach (var timer in expiryTimers)
        {
            try
            {
                timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // A sessão já foi encerrada por outro caminho.
            }
        }
    }

    // Chamado sob _gate.
    private void TryBlock(ApplicationRuleSet rules, int processId, string? executablePath, List<ProcessBlockedEventArgs> blocked)
    {
        if (executablePath is null)
        {
            // Sem caminho confiável não há identidade confirmada: nunca encerrar.
            _logger.LogDebug("Processo {ProcessId} ignorado: caminho do executável indisponível.", processId);
            return;
        }

        var rule = rules.Match(executablePath);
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

    /// <summary>
    /// Libera recursos sem notificar fim de sessão: no encerramento do aplicativo as sessões
    /// continuam persistidas e são restauradas na próxima execução.
    /// </summary>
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

        SessionEnded = null;
        foreach (var session in ActiveSessions)
        {
            EndSession(session.Id, SessionEndReason.EndedByUser);
        }
    }

    private sealed class ActiveSession(FocusSession session)
    {
        public FocusSession Session { get; } = session;

        public ITimer? ExpiryTimer { get; set; }
    }
}
