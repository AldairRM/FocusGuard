using FocusGuard.Domain.Applications;

namespace FocusGuard.Domain.Sessions;

/// <summary>
/// Sessão de foco com instantes em UTC e um snapshot imutável das regras ativas:
/// editar regras depois do início não altera a sessão.
/// </summary>
public sealed class FocusSession
{
    public static readonly TimeSpan MaxTimerDuration = TimeSpan.FromHours(24);

    private FocusSession(Guid id, DateTimeOffset startedAtUtc, DateTimeOffset endsAtUtc, ApplicationRuleSet rules)
    {
        Id = id;
        StartedAtUtc = startedAtUtc;
        EndsAtUtc = endsAtUtc;
        Rules = rules;
    }

    public Guid Id { get; }

    public DateTimeOffset StartedAtUtc { get; }

    public DateTimeOffset EndsAtUtc { get; }

    public TimeSpan Duration => EndsAtUtc - StartedAtUtc;

    public ApplicationRuleSet Rules { get; }

    public static FocusSession StartTimer(IEnumerable<ApplicationRule> rules, TimeSpan duration, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (duration <= TimeSpan.Zero || duration > MaxTimerDuration)
        {
            throw new ArgumentOutOfRangeException(
                nameof(duration), duration, $"A duração deve estar entre 1 segundo e {MaxTimerDuration.TotalHours} horas.");
        }

        var ruleSet = new ApplicationRuleSet(rules);
        if (ruleSet.IsEmpty)
        {
            throw new ArgumentException("A sessão precisa de pelo menos um programa bloqueado.", nameof(rules));
        }

        var startedAtUtc = now.ToUniversalTime();
        return new FocusSession(Guid.NewGuid(), startedAtUtc, startedAtUtc + duration, ruleSet);
    }

    public bool IsExpiredAt(DateTimeOffset now) => now >= EndsAtUtc;

    public TimeSpan RemainingAt(DateTimeOffset now)
    {
        var remaining = EndsAtUtc - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }
}
