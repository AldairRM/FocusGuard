using FocusGuard.Domain.Schedules;

namespace FocusGuard.Desktop.ViewModels;

public sealed class ScheduleItem
{
    public ScheduleItem(Schedule schedule, DateTimeOffset now, TimeZoneInfo zone)
    {
        Schedule = schedule;
        StatusText = Describe(schedule, now, zone);
    }

    public Schedule Schedule { get; }

    public Guid Id => Schedule.Id;

    public string DaysText => ScheduleText.Days(Schedule.Days);

    public string IntervalText => ScheduleText.Interval(Schedule);

    public string StatusText { get; }

    public bool IsEnabled => Schedule.IsEnabled;

    public string ToggleText => IsEnabled ? "Desativar" : "Ativar";

    public string AccessibleName => $"Rotina {DaysText}, {IntervalText}, {StatusText}";

    private static string Describe(Schedule schedule, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!schedule.IsEnabled)
        {
            return "desativada";
        }

        if (schedule.GetOccurrenceAt(now, zone) is { } current)
        {
            return $"em andamento até {Local(current.EndUtc, zone):HH:mm}";
        }

        if (schedule.GetNextOccurrence(now, zone) is { } next)
        {
            var start = Local(next.StartUtc, zone);
            var today = Local(now, zone).Date;
            var day = start.Date == today ? "hoje"
                : start.Date == today.AddDays(1) ? "amanhã"
                : ScheduleText.ShortName(start.DayOfWeek).ToLowerInvariant();
            return $"próxima: {day} às {start:HH:mm}";
        }

        return "";
    }

    private static DateTime Local(DateTimeOffset utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(utc, zone).DateTime;
}
