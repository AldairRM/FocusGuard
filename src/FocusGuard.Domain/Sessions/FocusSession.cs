using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;

namespace FocusGuard.Domain.Sessions;

/// <summary>
/// Sessão de foco com instantes em UTC e snapshot imutável do perfil (regras e política de
/// desbloqueio): editar o perfil depois do início não altera a sessão.
/// </summary>
public sealed class FocusSession
{
    public static readonly TimeSpan MaxTimerDuration = TimeSpan.FromHours(24);

    private FocusSession(
        Guid id,
        Guid profileId,
        string profileName,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endsAtUtc,
        ApplicationRuleSet rules,
        UnlockPolicy unlockPolicy)
    {
        Id = id;
        ProfileId = profileId;
        ProfileName = profileName;
        StartedAtUtc = startedAtUtc;
        EndsAtUtc = endsAtUtc;
        Rules = rules;
        UnlockPolicy = unlockPolicy;
    }

    public Guid Id { get; }

    public Guid ProfileId { get; }

    /// <summary>Nome do perfil no início da sessão.</summary>
    public string ProfileName { get; }

    public DateTimeOffset StartedAtUtc { get; }

    public DateTimeOffset EndsAtUtc { get; }

    public TimeSpan Duration => EndsAtUtc - StartedAtUtc;

    public ApplicationRuleSet Rules { get; }

    public UnlockPolicy UnlockPolicy { get; }

    public static FocusSession StartTimer(Profile profile, TimeSpan duration, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (duration <= TimeSpan.Zero || duration > MaxTimerDuration)
        {
            throw new ArgumentOutOfRangeException(
                nameof(duration), duration, $"A duração deve estar entre 1 segundo e {MaxTimerDuration.TotalHours} horas.");
        }

        var startedAtUtc = now.ToUniversalTime();
        return Create(Guid.NewGuid(), profile.Id, profile.Name, startedAtUtc, startedAtUtc + duration, profile.ApplicationRules, profile.UnlockPolicy);
    }

    /// <summary>Reconstrói uma sessão persistida (por exemplo, após reiniciar o computador).</summary>
    public static FocusSession Restore(
        Guid id,
        Guid profileId,
        string profileName,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endsAtUtc,
        IEnumerable<ApplicationRule> rules,
        UnlockPolicy unlockPolicy)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("O ID da sessão não pode ser vazio.", nameof(id));
        }

        if (endsAtUtc <= startedAtUtc || endsAtUtc - startedAtUtc > MaxTimerDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(endsAtUtc), endsAtUtc, "Intervalo de sessão inválido.");
        }

        return Create(id, profileId, profileName, startedAtUtc.ToUniversalTime(), endsAtUtc.ToUniversalTime(), rules, unlockPolicy);
    }

    private static FocusSession Create(
        Guid id,
        Guid profileId,
        string profileName,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endsAtUtc,
        IEnumerable<ApplicationRule> rules,
        UnlockPolicy unlockPolicy)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(unlockPolicy);

        var ruleSet = new ApplicationRuleSet(rules);
        if (ruleSet.IsEmpty)
        {
            throw new ArgumentException("A sessão precisa de pelo menos um programa bloqueado.", nameof(rules));
        }

        return new FocusSession(id, profileId, string.IsNullOrWhiteSpace(profileName) ? "Perfil" : profileName, startedAtUtc, endsAtUtc, ruleSet, unlockPolicy);
    }

    public bool IsExpiredAt(DateTimeOffset now) => now >= EndsAtUtc;

    public TimeSpan RemainingAt(DateTimeOffset now)
    {
        var remaining = EndsAtUtc - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>
    /// Se o relógio foi atrasado para antes do início, limita o fim a <c>agora + duração</c>:
    /// atrasar o relógio nunca prolonga a sessão além da duração escolhida.
    /// </summary>
    public FocusSession WithClockCorrection(DateTimeOffset now)
    {
        if (now >= StartedAtUtc)
        {
            return this;
        }

        var start = now.ToUniversalTime();
        return new FocusSession(Id, ProfileId, ProfileName, start, start + Duration, Rules, UnlockPolicy);
    }
}
