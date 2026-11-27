using FocusGuard.Application.Blocking;
using FocusGuard.Application.Rules;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Sessions;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application;

/// <summary>
/// Casos de uso da Etapa 1: cadastro em memória de programas e sessão por temporizador.
/// É a fronteira que a UI usa; na Etapa 4 passará a ser exposta pelo Worker via Named Pipes.
/// </summary>
public sealed class FocusService : IDisposable
{
    private readonly BlockingEngine _engine;
    private readonly RuleRegistrationService _registration;
    private readonly TimeProvider _time;
    private readonly ILogger<FocusService> _logger;
    private readonly Lock _gate = new();
    private readonly List<ApplicationRule> _rules = [];

    public FocusService(BlockingEngine engine, RuleRegistrationService registration, TimeProvider time, ILogger<FocusService> logger)
    {
        _engine = engine;
        _registration = registration;
        _time = time;
        _logger = logger;
        _engine.SessionEnded += OnSessionEnded;
        _engine.ProcessBlocked += OnProcessBlocked;
    }

    /// <summary>Sessão iniciada, encerrada ou regras alteradas. Pode vir de thread de segundo plano.</summary>
    public event EventHandler? StateChanged;

    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    /// <summary>Processo encerrado (ou tentativa falha). Pode vir de thread de segundo plano.</summary>
    public event EventHandler<ProcessBlockedEventArgs>? ProcessBlocked;

    public IReadOnlyList<ApplicationRule> Rules
    {
        get
        {
            lock (_gate)
            {
                return [.. _rules];
            }
        }
    }

    public FocusSession? ActiveSession => _engine.ActiveSession;

    public bool IsUsingFallbackPolling => _engine.IsUsingFallbackPolling;

    public TimeSpan? RemainingTime => ActiveSession?.RemainingAt(_time.GetUtcNow());

    public RuleRegistrationResult AddRule(string filePath)
    {
        if (ActiveSession is not null)
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.SessionActive);
        }

        var result = _registration.CreateRule(filePath);
        if (!result.Succeeded)
        {
            _logger.LogInformation("Cadastro recusado ({Error}).", result.Error);
            return result;
        }

        lock (_gate)
        {
            var existing = _rules.Find(r => r.ExecutablePath == result.Rule!.ExecutablePath);
            if (existing is not null)
            {
                return new RuleRegistrationResult(RuleRegistrationError.AlreadyRegistered, existing);
            }

            _rules.Add(result.Rule!);
        }

        _logger.LogInformation("Programa cadastrado: {DisplayName}.", result.Rule!.DisplayName);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    /// <summary>Remove uma regra. Bloqueado durante a sessão para não enfraquecer o bloqueio.</summary>
    public bool RemoveRule(Guid ruleId)
    {
        if (ActiveSession is not null)
        {
            return false;
        }

        bool removed;
        lock (_gate)
        {
            removed = _rules.RemoveAll(r => r.Id == ruleId) > 0;
        }

        if (removed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public FocusSession StartTimerSession(TimeSpan duration)
    {
        var session = FocusSession.StartTimer(Rules, duration, _time.GetUtcNow());
        _engine.Start(session);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return session;
    }

    /// <summary>
    /// Encerra a sessão antecipadamente. Na Etapa 1 todo bloqueio é de nível Normal
    /// (encerramento imediato); os demais níveis chegam na Etapa 2, validados aqui no motor.
    /// </summary>
    public bool EndSession() => _engine.Stop();

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        SessionEnded?.Invoke(this, e);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnProcessBlocked(object? sender, ProcessBlockedEventArgs e) => ProcessBlocked?.Invoke(this, e);

    public void Dispose()
    {
        _engine.SessionEnded -= OnSessionEnded;
        _engine.ProcessBlocked -= OnProcessBlocked;
    }
}
