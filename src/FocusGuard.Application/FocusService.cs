using System.Security.Cryptography;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application;

/// <summary>
/// Casos de uso de sessões: iniciar, restaurar após reinício e encerrar antecipadamente conforme o
/// nível de desbloqueio. É a autoridade sobre o encerramento: a UI só apresenta os desafios.
/// Na Etapa 4 passará a ser exposto pelo Worker via Named Pipes.
/// </summary>
public sealed class FocusService : IDisposable
{
    // Sem caracteres ambíguos (0/o, 1/l/i) para que o texto do nível Difícil seja legível.
    private const string ChallengeAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int ChallengeWordLength = 5;

    private readonly BlockingEngine _engine;
    private readonly IProfileRepository _profiles;
    private readonly ISessionRepository _sessions;
    private readonly TimeProvider _time;
    private readonly UnlockOptions _options;
    private readonly ILogger<FocusService> _logger;
    private readonly Lock _gate = new();

    // Serializa inícios (UI e rotinas em threads diferentes): uma sessão por perfil.
    private readonly Lock _startGate = new();
    private readonly Dictionary<Guid, UnlockAttempt> _attempts = [];

    public FocusService(
        BlockingEngine engine,
        IProfileRepository profiles,
        ISessionRepository sessions,
        TimeProvider time,
        UnlockOptions options,
        ILogger<FocusService> logger)
    {
        _engine = engine;
        _profiles = profiles;
        _sessions = sessions;
        _time = time;
        _options = options;
        _logger = logger;
        _engine.SessionEnded += OnSessionEnded;
        _engine.ProcessBlocked += OnProcessBlocked;
    }

    /// <summary>Sessão iniciada ou encerrada. Pode vir de thread de segundo plano.</summary>
    public event EventHandler? StateChanged;

    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    /// <summary>Processo encerrado (ou tentativa falha). Pode vir de thread de segundo plano.</summary>
    public event EventHandler<ProcessBlockedEventArgs>? ProcessBlocked;

    public IReadOnlyList<FocusSession> ActiveSessions => _engine.ActiveSessions;

    public bool IsUsingFallbackPolling => _engine.IsUsingFallbackPolling;

    public DateTimeOffset UtcNow => _time.GetUtcNow();

    public FocusSession? FindSession(Guid sessionId) => _engine.FindSession(sessionId);

    public FocusSession? FindActiveSessionForProfile(Guid profileId) =>
        _engine.ActiveSessions.FirstOrDefault(s => s.ProfileId == profileId);

    /// <summary>
    /// Retoma as sessões persistidas que ainda não terminaram (após reiniciar o app ou o computador).
    /// O tempo continua contando enquanto o app está fechado: a duração nunca é reiniciada.
    /// </summary>
    public IReadOnlyList<FocusSession> RestoreSessions()
    {
        var restored = new List<FocusSession>();
        foreach (var stored in _sessions.GetUnfinished())
        {
            var now = _time.GetUtcNow();
            if (stored.IsExpiredAt(now))
            {
                TryMarkEnded(stored.Id, SessionEndReason.Expired, now);
                _logger.LogInformation("Sessão {SessionId} expirou enquanto o FocusGuard estava fechado.", stored.Id);
                continue;
            }

            var session = stored.WithClockCorrection(now);
            if (!ReferenceEquals(session, stored))
            {
                _logger.LogWarning("Relógio anterior ao início da sessão {SessionId}; fim limitado à duração original.", stored.Id);
            }

            try
            {
                _engine.Start(session);
                restored.Add(session);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Sessão {SessionId} não pôde ser restaurada.", stored.Id);
            }
        }

        if (restored.Count > 0)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return restored;
    }

    public StartSessionResult StartTimerSession(Guid profileId, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || duration > FocusSession.MaxTimerDuration)
        {
            return new StartSessionResult(StartSessionError.InvalidDuration);
        }

        return StartSession(profileId, (profile, now) => FocusSession.StartTimer(profile, duration, now));
    }

    /// <summary>
    /// Inicia a sessão de uma ocorrência de rotina, do momento atual até o fim da ocorrência. Cada
    /// ocorrência gera no máximo uma sessão: se ela foi encerrada antes do fim, não recomeça.
    /// </summary>
    public StartSessionResult StartScheduledSession(Schedule schedule, ScheduleOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(schedule);

        return StartSession(schedule.ProfileId, (profile, now) =>
        {
            if (!occurrence.Contains(now))
            {
                return StartSessionError.OccurrenceNotActive;
            }

            if (_sessions.HasSessionForOccurrence(schedule.Id, occurrence.StartUtc))
            {
                return StartSessionError.OccurrenceAlreadyHandled;
            }

            return FocusSession.StartScheduled(profile, schedule.Id, occurrence, now);
        });
    }

    private StartSessionResult StartSession(Guid profileId, Func<Profile, DateTimeOffset, SessionCreation> create)
    {
        FocusSession session;
        lock (_startGate)
        {
            var profile = _profiles.Find(profileId);
            if (profile is null)
            {
                return new StartSessionResult(StartSessionError.ProfileNotFound);
            }

            if (FindActiveSessionForProfile(profileId) is not null)
            {
                return new StartSessionResult(StartSessionError.AlreadyActive);
            }

            if (profile.ApplicationRules.Count == 0)
            {
                return new StartSessionResult(StartSessionError.NoRules);
            }

            var created = create(profile, _time.GetUtcNow());
            if (created.Session is null)
            {
                return new StartSessionResult(created.Error);
            }

            session = created.Session;

            // Persistir antes de bloquear: se o app cair logo depois, a sessão é restaurada.
            _sessions.Add(session);
            try
            {
                _engine.Start(session);
            }
            catch (InvalidOperationException)
            {
                TryMarkEnded(session.Id, SessionEndReason.EndedByUser, _time.GetUtcNow());
                throw;
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return new StartSessionResult(StartSessionError.None, session);
    }

    /// <summary>
    /// Inicia (ou repete) o desafio de desbloqueio. Moderado: a espera começa agora. Difícil: gera um
    /// novo texto aleatório. Retorna <c>null</c> se a sessão não está ativa.
    /// </summary>
    public UnlockChallenge? RequestUnlock(Guid sessionId)
    {
        var session = _engine.FindSession(sessionId);
        if (session is null)
        {
            return null;
        }

        var level = session.UnlockPolicy.Level;
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var attempt = GetAttempt(sessionId);
            switch (level)
            {
                case UnlockLevel.Moderate:
                    attempt.AvailableAtUtc = now + UnlockPolicy.ModerateWait;
                    return new UnlockChallenge(sessionId, level, AvailableAtUtc: attempt.AvailableAtUtc);

                case UnlockLevel.Hard:
                    attempt.Text = GenerateChallengeText(UnlockPolicy.HardTextLength);
                    return new UnlockChallenge(sessionId, level, TextToType: attempt.Text);

                default:
                    return new UnlockChallenge(sessionId, level);
            }
        }
    }

    /// <summary>
    /// Encerra a sessão antes do fim se o nível de desbloqueio permitir. <paramref name="response"/> é o
    /// texto digitado (Difícil) ou a senha (Protegido). A senha nunca é registrada em log.
    /// </summary>
    public EndSessionResult TryEndSession(Guid sessionId, string? response = null)
    {
        var session = _engine.FindSession(sessionId);
        if (session is null)
        {
            return new EndSessionResult(EndSessionStatus.SessionNotFound);
        }

        var check = CheckUnlock(session, response);
        if (check is not null)
        {
            _logger.LogInformation("Encerramento antecipado da sessão {SessionId} recusado: {Status}.", sessionId, check.Status);
            return check;
        }

        if (!_engine.End(sessionId))
        {
            return new EndSessionResult(EndSessionStatus.SessionNotFound);
        }

        return new EndSessionResult(EndSessionStatus.Ended);
    }

    /// <summary>Retorna <c>null</c> se o encerramento é permitido.</summary>
    private EndSessionResult? CheckUnlock(FocusSession session, string? response)
    {
        var now = _time.GetUtcNow();
        var policy = session.UnlockPolicy;

        switch (policy.Level)
        {
            case UnlockLevel.Normal:
                return null;

            case UnlockLevel.Strict:
                return new EndSessionResult(EndSessionStatus.NotAllowed, session.EndsAtUtc);

            case UnlockLevel.Moderate:
                lock (_gate)
                {
                    var availableAt = _attempts.GetValueOrDefault(session.Id)?.AvailableAtUtc;
                    if (availableAt is null || now > availableAt + _options.ModerateConfirmationWindow)
                    {
                        return new EndSessionResult(EndSessionStatus.ChallengeRequired);
                    }

                    return now < availableAt ? new EndSessionResult(EndSessionStatus.WaitRequired, availableAt) : null;
                }

            case UnlockLevel.Hard:
                lock (_gate)
                {
                    var text = _attempts.GetValueOrDefault(session.Id)?.Text;
                    if (text is null)
                    {
                        return new EndSessionResult(EndSessionStatus.ChallengeRequired);
                    }

                    return string.Equals(response?.TrimEnd(), text, StringComparison.Ordinal)
                        ? null
                        : new EndSessionResult(EndSessionStatus.WrongResponse);
                }

            case UnlockLevel.Protected:
                lock (_gate)
                {
                    var lockedUntil = GetAttempt(session.Id).LockedUntilUtc;
                    if (lockedUntil > now)
                    {
                        return new EndSessionResult(EndSessionStatus.TooManyAttempts, lockedUntil);
                    }
                }

                // PBKDF2 é lento de propósito; verificar fora do lock.
                if (policy.Password?.Verify(response) == true)
                {
                    return null;
                }

                lock (_gate)
                {
                    var attempt = GetAttempt(session.Id);
                    attempt.FailedPasswords++;
                    if (attempt.FailedPasswords < _options.MaxPasswordAttempts)
                    {
                        return new EndSessionResult(EndSessionStatus.WrongResponse);
                    }

                    attempt.FailedPasswords = 0;
                    attempt.LockedUntilUtc = now + _options.PasswordLockout;
                    return new EndSessionResult(EndSessionStatus.TooManyAttempts, attempt.LockedUntilUtc);
                }

            default:
                return new EndSessionResult(EndSessionStatus.NotAllowed);
        }
    }

    // Chamado sob _gate.
    private UnlockAttempt GetAttempt(Guid sessionId)
    {
        if (!_attempts.TryGetValue(sessionId, out var attempt))
        {
            attempt = new UnlockAttempt();
            _attempts.Add(sessionId, attempt);
        }

        return attempt;
    }

    /// <summary>Texto aleatório em grupos de 5 caracteres separados por espaço, com o tamanho exato.</summary>
    internal static string GenerateChallengeText(int length)
    {
        var chars = RandomNumberGenerator.GetItems<char>(ChallengeAlphabet, length);
        for (var i = ChallengeWordLength; i < length - 1; i += ChallengeWordLength + 1)
        {
            chars[i] = ' ';
        }

        return new string(chars);
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        lock (_gate)
        {
            _attempts.Remove(e.Session.Id);
        }

        TryMarkEnded(e.Session.Id, e.Reason, _time.GetUtcNow());
        SessionEnded?.Invoke(this, e);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TryMarkEnded(Guid sessionId, SessionEndReason reason, DateTimeOffset endedAtUtc)
    {
        try
        {
            _sessions.MarkEnded(sessionId, reason, endedAtUtc);
        }
        catch (StorageException ex)
        {
            // A sessão seria restaurada na próxima execução (lado seguro: bloqueia mais, não menos).
            _logger.LogError(ex, "Falha ao registrar o fim da sessão {SessionId}.", sessionId);
        }
    }

    private void OnProcessBlocked(object? sender, ProcessBlockedEventArgs e) => ProcessBlocked?.Invoke(this, e);

    public void Dispose()
    {
        _engine.SessionEnded -= OnSessionEnded;
        _engine.ProcessBlocked -= OnProcessBlocked;
    }

    /// <summary>Sessão criada ou motivo da recusa.</summary>
    private readonly record struct SessionCreation(FocusSession? Session, StartSessionError Error)
    {
        public static implicit operator SessionCreation(FocusSession session) => new(session, StartSessionError.None);

        public static implicit operator SessionCreation(StartSessionError error) => new(null, error);
    }

    private sealed class UnlockAttempt
    {
        public DateTimeOffset? AvailableAtUtc { get; set; }

        public string? Text { get; set; }

        public int FailedPasswords { get; set; }

        public DateTimeOffset? LockedUntilUtc { get; set; }
    }
}
