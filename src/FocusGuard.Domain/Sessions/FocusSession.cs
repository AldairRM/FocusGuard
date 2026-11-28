using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Websites;

namespace FocusGuard.Domain.Sessions;

/// <summary>
/// Sessão de foco com instantes em UTC e snapshot imutável do perfil (regras e política de
/// desbloqueio): editar o perfil depois do início não altera a sessão.
/// </summary>
public sealed class FocusSession
{
    public static readonly TimeSpan MaxTimerDuration = TimeSpan.FromHours(24);

    /// <summary>Limite de qualquer sessão: rotinas de quase 24 h podem ganhar 1 h no horário de verão.</summary>
    public static readonly TimeSpan MaxSessionDuration = TimeSpan.FromHours(25);

    private FocusSession(
        Guid id,
        Guid profileId,
        string profileName,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endsAtUtc,
        ApplicationRuleSet rules,
        UnlockPolicy unlockPolicy,
        ScheduleOrigin? schedule,
        IReadOnlyList<WebsiteRule> websiteRules)
    {
        Id = id;
        ProfileId = profileId;
        ProfileName = profileName;
        StartedAtUtc = startedAtUtc;
        EndsAtUtc = endsAtUtc;
        Rules = rules;
        UnlockPolicy = unlockPolicy;
        Schedule = schedule;
        WebsiteRules = websiteRules;
    }

    public Guid Id { get; }

    public Guid ProfileId { get; }

    /// <summary>Nome do perfil no início da sessão.</summary>
    public string ProfileName { get; }

    public DateTimeOffset StartedAtUtc { get; }

    public DateTimeOffset EndsAtUtc { get; }

    public TimeSpan Duration => EndsAtUtc - StartedAtUtc;

    /// <summary>Programas bloqueados (snapshot). Pode ser vazio se a sessão só bloqueia sites.</summary>
    public ApplicationRuleSet Rules { get; }

    /// <summary>Sites bloqueados e exceções (snapshot), aplicados pela extensão do navegador.</summary>
    public IReadOnlyList<WebsiteRule> WebsiteRules { get; }

    public UnlockPolicy UnlockPolicy { get; }

    /// <summary>Rotina e ocorrência que iniciaram a sessão; <c>null</c> para o temporizador manual.</summary>
    public ScheduleOrigin? Schedule { get; }

    public bool IsScheduled => Schedule is not null;

    public static FocusSession StartTimer(Profile profile, TimeSpan duration, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (duration <= TimeSpan.Zero || duration > MaxTimerDuration)
        {
            throw new ArgumentOutOfRangeException(
                nameof(duration), duration, $"A duração deve estar entre 1 segundo e {MaxTimerDuration.TotalHours} horas.");
        }

        var startedAtUtc = now.ToUniversalTime();
        return Create(Guid.NewGuid(), profile.Id, profile.Name, startedAtUtc, startedAtUtc + duration, profile.ApplicationRules, profile.UnlockPolicy, schedule: null, profile.WebsiteRules);
    }

    /// <summary>
    /// Sessão de uma rotina: começa agora (o app pode ter sido aberto no meio da rotina) e termina no
    /// fim da ocorrência.
    /// </summary>
    public static FocusSession StartScheduled(Profile profile, Guid scheduleId, ScheduleOccurrence occurrence, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var startedAtUtc = now.ToUniversalTime();
        if (!occurrence.Contains(startedAtUtc) || occurrence.EndUtc - occurrence.StartUtc > MaxSessionDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(occurrence), occurrence, "A ocorrência da rotina não está em andamento.");
        }

        return Create(
            Guid.NewGuid(),
            profile.Id,
            profile.Name,
            startedAtUtc,
            occurrence.EndUtc,
            profile.ApplicationRules,
            profile.UnlockPolicy,
            new ScheduleOrigin(scheduleId, occurrence.StartUtc),
            profile.WebsiteRules);
    }

    /// <summary>Reconstrói uma sessão persistida (por exemplo, após reiniciar o computador).</summary>
    public static FocusSession Restore(
        Guid id,
        Guid profileId,
        string profileName,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endsAtUtc,
        IEnumerable<ApplicationRule> rules,
        UnlockPolicy unlockPolicy,
        ScheduleOrigin? schedule = null,
        IEnumerable<WebsiteRule>? websiteRules = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("O ID da sessão não pode ser vazio.", nameof(id));
        }

        if (endsAtUtc <= startedAtUtc || endsAtUtc - startedAtUtc > MaxSessionDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(endsAtUtc), endsAtUtc, "Intervalo de sessão inválido.");
        }

        return Create(id, profileId, profileName, startedAtUtc.ToUniversalTime(), endsAtUtc.ToUniversalTime(), rules, unlockPolicy, schedule, websiteRules ?? []);
    }

    private static FocusSession Create(
        Guid id,
        Guid profileId,
        string profileName,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endsAtUtc,
        IEnumerable<ApplicationRule> rules,
        UnlockPolicy unlockPolicy,
        ScheduleOrigin? schedule,
        IEnumerable<WebsiteRule> websiteRules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(unlockPolicy);
        ArgumentNullException.ThrowIfNull(websiteRules);

        var ruleSet = new ApplicationRuleSet(rules);
        IReadOnlyList<WebsiteRule> sites = [.. websiteRules];
        if (ruleSet.IsEmpty && sites.All(r => r.IsException))
        {
            throw new ArgumentException("A sessão precisa de pelo menos um programa ou site bloqueado.", nameof(rules));
        }

        return new FocusSession(id, profileId, string.IsNullOrWhiteSpace(profileName) ? "Perfil" : profileName, startedAtUtc, endsAtUtc, ruleSet, unlockPolicy, schedule, sites);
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
        return new FocusSession(Id, ProfileId, ProfileName, start, start + Duration, Rules, UnlockPolicy, Schedule, WebsiteRules);
    }
}

/// <summary>Identifica a ocorrência de rotina que originou uma sessão.</summary>
public sealed record ScheduleOrigin(Guid ScheduleId, DateTimeOffset OccurrenceStartUtc);
