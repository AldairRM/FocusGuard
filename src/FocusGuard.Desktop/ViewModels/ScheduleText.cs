using System.Globalization;
using FocusGuard.Domain.Schedules;

namespace FocusGuard.Desktop.ViewModels;

/// <summary>Textos em PT-BR para rotinas.</summary>
public static class ScheduleText
{
    /// <summary>Ordem usada na interface: semana começando na segunda-feira.</summary>
    public static IReadOnlyList<DayOfWeek> DayOrder { get; } =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
    ];

    public static string ShortName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Seg",
        DayOfWeek.Tuesday => "Ter",
        DayOfWeek.Wednesday => "Qua",
        DayOfWeek.Thursday => "Qui",
        DayOfWeek.Friday => "Sex",
        DayOfWeek.Saturday => "Sáb",
        _ => "Dom",
    };

    public static string FullName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Segunda-feira",
        DayOfWeek.Tuesday => "Terça-feira",
        DayOfWeek.Wednesday => "Quarta-feira",
        DayOfWeek.Thursday => "Quinta-feira",
        DayOfWeek.Friday => "Sexta-feira",
        DayOfWeek.Saturday => "Sábado",
        _ => "Domingo",
    };

    public static WeekDays Flag(DayOfWeek day) => (WeekDays)(1 << (int)day);

    public static string Days(WeekDays days) => days switch
    {
        WeekDays.All => "Todos os dias",
        WeekDays.Weekdays => "Dias úteis",
        WeekDays.Saturday | WeekDays.Sunday => "Fins de semana",
        _ => string.Join(", ", DayOrder.Where(d => (days & Flag(d)) != 0).Select(ShortName)),
    };

    public static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Interval(Schedule schedule) =>
        $"{Time(schedule.Start)}–{Time(schedule.End)}{(schedule.CrossesMidnight ? " (até o dia seguinte)" : "")}";

    /// <summary>Aceita "9", "09:30", "9h", "9h30" e "0930".</summary>
    public static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        var value = text?.Trim().ToLowerInvariant().Replace('h', ':').TrimEnd(':') ?? "";
        if (value.Length == 4 && value.All(char.IsAsciiDigit))
        {
            value = value.Insert(2, ":");
        }

        var parts = value.Split(':');
        if (parts.Length is < 1 or > 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || hour is < 0 or > 23)
        {
            return false;
        }

        var minute = 0;
        if (parts.Length == 2
            && (parts[1].Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute) || minute > 59))
        {
            return false;
        }

        time = new TimeOnly(hour, minute);
        return true;
    }
}
