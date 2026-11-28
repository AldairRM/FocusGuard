namespace FocusGuard.Domain.Schedules;

/// <summary>Dias da semana em que uma rotina começa.</summary>
[Flags]
public enum WeekDays
{
    None = 0,
    Sunday = 1 << DayOfWeek.Sunday,
    Monday = 1 << DayOfWeek.Monday,
    Tuesday = 1 << DayOfWeek.Tuesday,
    Wednesday = 1 << DayOfWeek.Wednesday,
    Thursday = 1 << DayOfWeek.Thursday,
    Friday = 1 << DayOfWeek.Friday,
    Saturday = 1 << DayOfWeek.Saturday,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    All = Weekdays | Saturday | Sunday,
}

/// <summary>Uma ocorrência concreta de uma rotina, em UTC. <see cref="StartUtc"/> a identifica.</summary>
public readonly record struct ScheduleOccurrence(DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public bool Contains(DateTimeOffset now) => now >= StartUtc && now < EndUtc;
}

/// <summary>
/// Rotina semanal de um perfil: nos dias marcados, bloqueia do horário de início ao de fim (hora
/// local). Se o fim é menor que o início (ex.: 22:00–06:00), a ocorrência termina no dia seguinte e
/// pertence ao dia em que começa.
/// </summary>
public sealed class Schedule
{
    public Schedule(Guid id, Guid profileId, WeekDays days, TimeOnly start, TimeOnly end, bool isEnabled = true)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("O ID da rotina não pode ser vazio.", nameof(id));
        }

        if (!IsValid(days, start, end))
        {
            throw new ArgumentException("Rotina inválida: escolha ao menos um dia e horários diferentes, em minutos inteiros.");
        }

        Id = id;
        ProfileId = profileId;
        Days = days;
        Start = start;
        End = end;
        IsEnabled = isEnabled;
    }

    public Guid Id { get; }

    public Guid ProfileId { get; }

    public WeekDays Days { get; }

    public TimeOnly Start { get; }

    public TimeOnly End { get; }

    public bool IsEnabled { get; }

    public bool CrossesMidnight => End < Start;

    /// <summary>Duração nominal (horário de verão pode somar ou tirar uma hora numa ocorrência).</summary>
    public TimeSpan NominalDuration => CrossesMidnight ? TimeSpan.FromDays(1) - (Start - End) : End - Start;

    public static bool IsValid(WeekDays days, TimeOnly start, TimeOnly end) =>
        days != WeekDays.None
        && (days & ~WeekDays.All) == 0
        && start != end
        && IsWholeMinute(start)
        && IsWholeMinute(end);

    public bool StartsOn(DayOfWeek day) => (Days & (WeekDays)(1 << (int)day)) != 0;

    public Schedule With(WeekDays days, TimeOnly start, TimeOnly end, bool isEnabled) =>
        new(Id, ProfileId, days, start, end, isEnabled);

    /// <summary>Ocorrência em andamento em <paramref name="now"/>, ou <c>null</c>. Ignora <see cref="IsEnabled"/>.</summary>
    public ScheduleOccurrence? GetOccurrenceAt(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

        // Uma ocorrência que cruza a meia-noite pode ter começado ontem.
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            if (OccurrenceStartingOn(day, zone) is { } occurrence && occurrence.Contains(now))
            {
                return occurrence;
            }
        }

        return null;
    }

    /// <summary>Próxima ocorrência que começa depois de <paramref name="now"/>. Ignora <see cref="IsEnabled"/>.</summary>
    public ScheduleOccurrence? GetNextOccurrence(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        for (var offset = 0; offset <= 8; offset++)
        {
            if (OccurrenceStartingOn(today.AddDays(offset), zone) is { } occurrence && occurrence.StartUtc > now)
            {
                return occurrence;
            }
        }

        return null;
    }

    private ScheduleOccurrence? OccurrenceStartingOn(DateOnly day, TimeZoneInfo zone)
    {
        if (!StartsOn(day.DayOfWeek))
        {
            return null;
        }

        var start = ToUtc(day.ToDateTime(Start), zone);
        var end = ToUtc((CrossesMidnight ? day.AddDays(1) : day).ToDateTime(End), zone);
        return end > start ? new ScheduleOccurrence(start, end) : null;
    }

    /// <summary>
    /// Converte hora local em UTC. Horário inexistente (adiantamento do horário de verão) avança até o
    /// primeiro minuto válido; horário ambíguo (atraso) usa a primeira ocorrência.
    /// </summary>
    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60)
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static bool IsWholeMinute(TimeOnly time) => time.Second == 0 && time.Millisecond == 0 && time.Microsecond == 0;
}
