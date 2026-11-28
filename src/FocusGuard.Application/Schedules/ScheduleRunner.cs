using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application.Schedules;

public sealed class ScheduleRunnerOptions
{
    /// <summary>
    /// Intervalo máximo entre verificações, mesmo sem rotina próxima: cobre suspensão, alteração de
    /// relógio ou fuso e retomada depois que outra sessão do perfil termina.
    /// </summary>
    public TimeSpan MaxCheckInterval { get; init; } = TimeSpan.FromMinutes(1);
}

public sealed class ScheduledSessionStartedEventArgs(FocusSession session) : EventArgs
{
    public FocusSession Session { get; } = session;
}

/// <summary>
/// Inicia sessões de rotina quando uma ocorrência está em andamento. O timer aponta para o próximo
/// início (no máximo <see cref="ScheduleRunnerOptions.MaxCheckInterval"/>); mudanças em rotinas,
/// perfis ou o fim de uma sessão disparam nova verificação. Quem decide se a sessão pode começar é
/// o <see cref="FocusService"/> (uma sessão por perfil, uma por ocorrência).
/// </summary>
public sealed class ScheduleRunner : IDisposable
{
    private static readonly TimeSpan MinDelay = TimeSpan.FromMilliseconds(100);

    private readonly FocusService _focus;
    private readonly ScheduleService _schedules;
    private readonly ProfileService _profiles;
    private readonly TimeProvider _time;
    private readonly ScheduleRunnerOptions _options;
    private readonly ILogger<ScheduleRunner> _logger;
    private readonly Lock _gate = new();
    private readonly HashSet<(Guid ScheduleId, DateTimeOffset OccurrenceStart)> _reportedSkips = [];
    private ITimer? _timer;
    private bool _disposed;

    public ScheduleRunner(
        FocusService focus,
        ScheduleService schedules,
        ProfileService profiles,
        TimeProvider time,
        ScheduleRunnerOptions options,
        ILogger<ScheduleRunner> logger)
    {
        _focus = focus;
        _schedules = schedules;
        _profiles = profiles;
        _time = time;
        _options = options;
        _logger = logger;
    }

    /// <summary>Sessão iniciada por uma rotina. Pode vir de thread de segundo plano.</summary>
    public event EventHandler<ScheduledSessionStartedEventArgs>? ScheduledSessionStarted;

    /// <summary>Começa a acompanhar as rotinas. Chame depois de restaurar as sessões persistidas.</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_timer is not null)
            {
                return;
            }

            _timer = _time.CreateTimer(_ => Evaluate(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _focus.SessionEnded += OnSessionEnded;
            _schedules.SchedulesChanged += OnChanged;
            _profiles.ProfilesChanged += OnChanged;
        }

        Evaluate();
    }

    /// <summary>Inicia as sessões das rotinas em andamento e reprograma a próxima verificação.</summary>
    public void Evaluate()
    {
        var started = new List<FocusSession>();
        lock (_gate)
        {
            if (_disposed || _timer is null)
            {
                return;
            }

            var now = _time.GetUtcNow();
            var zone = _time.LocalTimeZone;
            DateTimeOffset? nextStart = null;

            try
            {
                foreach (var schedule in _schedules.GetAll().Where(s => s.IsEnabled))
                {
                    if (schedule.GetOccurrenceAt(now, zone) is { } occurrence)
                    {
                        TryStart(schedule, occurrence, started);
                    }

                    if (schedule.GetNextOccurrence(now, zone) is { } next && (nextStart is null || next.StartUtc < nextStart))
                    {
                        nextStart = next.StartUtc;
                    }
                }
            }
            catch (StorageException ex)
            {
                _logger.LogError(ex, "Falha ao ler as rotinas; nova tentativa em {Interval}.", _options.MaxCheckInterval);
            }

            var delay = _options.MaxCheckInterval;
            if (nextStart is { } start && start - now < delay)
            {
                delay = start - now < MinDelay ? MinDelay : start - now;
            }

            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }

        foreach (var session in started)
        {
            ScheduledSessionStarted?.Invoke(this, new ScheduledSessionStartedEventArgs(session));
        }
    }

    // Chamado sob _gate.
    private void TryStart(Schedule schedule, ScheduleOccurrence occurrence, List<FocusSession> started)
    {
        StartSessionResult result;
        try
        {
            result = _focus.StartScheduledSession(schedule, occurrence);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Rotina {ScheduleId} não pôde iniciar a sessão.", schedule.Id);
            return;
        }

        switch (result.Error)
        {
            case StartSessionError.None:
                started.Add(result.Session!);
                _logger.LogInformation("Rotina {ScheduleId} iniciou a sessão {SessionId} até {EndsAtUtc:O}.", schedule.Id, result.Session!.Id, occurrence.EndUtc);
                break;

            case StartSessionError.AlreadyActive or StartSessionError.OccurrenceAlreadyHandled or StartSessionError.OccurrenceNotActive:
                // Esperado: outra sessão do perfil (que, ao terminar, dispara nova verificação) ou
                // ocorrência já cumprida/encerrada pelo usuário.
                break;

            default:
                if (_reportedSkips.Add((schedule.Id, occurrence.StartUtc)))
                {
                    _logger.LogInformation("Rotina {ScheduleId} em andamento, mas a sessão não foi iniciada: {Error}.", schedule.Id, result.Error);
                }

                break;
        }
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => Evaluate();

    private void OnChanged(object? sender, EventArgs e) => Evaluate();

    public void Dispose()
    {
        ITimer? timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timer = _timer;
            _timer = null;
            if (timer is not null)
            {
                _focus.SessionEnded -= OnSessionEnded;
                _schedules.SchedulesChanged -= OnChanged;
                _profiles.ProfilesChanged -= OnChanged;
            }
        }

        timer?.Dispose();
    }
}
