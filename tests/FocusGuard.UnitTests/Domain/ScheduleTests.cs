using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using static FocusGuard.UnitTests.TestData;

namespace FocusGuard.UnitTests.Domain;

public sealed class ScheduleTests
{
    // 2026-11-26 é quinta-feira.
    private static readonly Schedule ThursdayFriday = new(
        Guid.NewGuid(), Guid.NewGuid(), WeekDays.Thursday | WeekDays.Friday, new TimeOnly(9, 0), new TimeOnly(18, 0));

    [Fact]
    public void Occurrence_runs_from_start_inclusive_to_end_exclusive_on_selected_days()
    {
        Assert.Null(ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 25, 12), Brasilia)); // quarta
        Assert.Null(ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 26, 8, 59), Brasilia));

        var occurrence = ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 26, 9), Brasilia);
        Assert.Equal(new ScheduleOccurrence(BrasiliaTime(2026, 11, 26, 9), BrasiliaTime(2026, 11, 26, 18)), occurrence);
        Assert.Equal(occurrence, ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 26, 17, 59), Brasilia));

        Assert.Null(ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 26, 18), Brasilia));
        Assert.NotNull(ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 27, 10), Brasilia)); // sexta
        Assert.Null(ThursdayFriday.GetOccurrenceAt(BrasiliaTime(2026, 11, 28, 10), Brasilia)); // sábado
    }

    [Fact]
    public void Next_occurrence_skips_to_the_following_selected_day()
    {
        Assert.Equal(BrasiliaTime(2026, 11, 26, 9), ThursdayFriday.GetNextOccurrence(BrasiliaTime(2026, 11, 25, 10), Brasilia)!.Value.StartUtc);
        Assert.Equal(BrasiliaTime(2026, 11, 27, 9), ThursdayFriday.GetNextOccurrence(BrasiliaTime(2026, 11, 26, 10), Brasilia)!.Value.StartUtc);
        Assert.Equal(BrasiliaTime(2026, 12, 3, 9), ThursdayFriday.GetNextOccurrence(BrasiliaTime(2026, 11, 27, 18, 30), Brasilia)!.Value.StartUtc);
    }

    [Fact]
    public void Overnight_schedule_belongs_to_the_day_it_starts()
    {
        var friday = new Schedule(Guid.NewGuid(), Guid.NewGuid(), WeekDays.Friday, new TimeOnly(22, 0), new TimeOnly(6, 0));

        Assert.True(friday.CrossesMidnight);
        Assert.Equal(TimeSpan.FromHours(8), friday.NominalDuration);

        var expected = new ScheduleOccurrence(BrasiliaTime(2026, 11, 27, 22), BrasiliaTime(2026, 11, 28, 6));
        Assert.Equal(expected, friday.GetOccurrenceAt(BrasiliaTime(2026, 11, 27, 23), Brasilia));
        Assert.Equal(expected, friday.GetOccurrenceAt(BrasiliaTime(2026, 11, 28, 5, 59), Brasilia));
        Assert.Null(friday.GetOccurrenceAt(BrasiliaTime(2026, 11, 28, 6), Brasilia));
        Assert.Null(friday.GetOccurrenceAt(BrasiliaTime(2026, 11, 28, 23), Brasilia));
        Assert.Null(friday.GetOccurrenceAt(BrasiliaTime(2026, 11, 26, 3), Brasilia)); // quarta não está marcada
    }

    [Fact]
    public void Start_inside_the_spring_forward_gap_moves_to_the_first_valid_minute()
    {
        // 01/11/2026 (domingo): 00:00 vira 01:00 (UTC−2).
        var sunday = new Schedule(Guid.NewGuid(), Guid.NewGuid(), WeekDays.Sunday, new TimeOnly(0, 30), new TimeOnly(2, 0));

        var occurrence = sunday.GetNextOccurrence(new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero), BrasiliaWithDst)!.Value;

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero), occurrence.StartUtc); // 01:00 local
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero), occurrence.EndUtc); // 02:00 local
    }

    [Fact]
    public void Fall_back_uses_real_elapsed_time_and_first_ambiguous_instant()
    {
        // 21/02/2027 (domingo): 00:00 volta para 23:00 de sábado (UTC−2 → UTC−3).
        var overnight = new Schedule(Guid.NewGuid(), Guid.NewGuid(), WeekDays.Saturday, new TimeOnly(22, 0), new TimeOnly(6, 0));
        var occurrence = overnight.GetOccurrenceAt(new DateTimeOffset(2027, 2, 21, 3, 0, 0, TimeSpan.Zero), BrasiliaWithDst)!.Value;

        Assert.Equal(new DateTimeOffset(2027, 2, 21, 0, 0, 0, TimeSpan.Zero), occurrence.StartUtc); // 22:00 UTC−2
        Assert.Equal(new DateTimeOffset(2027, 2, 21, 9, 0, 0, TimeSpan.Zero), occurrence.EndUtc); // 06:00 UTC−3
        Assert.Equal(TimeSpan.FromHours(9), occurrence.EndUtc - occurrence.StartUtc);

        var ambiguous = new Schedule(Guid.NewGuid(), Guid.NewGuid(), WeekDays.Saturday, new TimeOnly(23, 30), new TimeOnly(23, 45));
        var first = ambiguous.GetNextOccurrence(new DateTimeOffset(2027, 2, 20, 12, 0, 0, TimeSpan.Zero), BrasiliaWithDst)!.Value;
        Assert.Equal(new DateTimeOffset(2027, 2, 21, 1, 30, 0, TimeSpan.Zero), first.StartUtc);
    }

    [Theory]
    [InlineData(WeekDays.None, 9, 0, 18, 0)]
    [InlineData((WeekDays)128, 9, 0, 18, 0)]
    [InlineData(WeekDays.Monday, 9, 0, 9, 0)]
    public void Invalid_schedules_are_rejected(WeekDays days, int startHour, int startMinute, int endHour, int endMinute)
    {
        var start = new TimeOnly(startHour, startMinute);
        var end = new TimeOnly(endHour, endMinute);

        Assert.False(Schedule.IsValid(days, start, end));
        Assert.Throws<ArgumentException>(() => new Schedule(Guid.NewGuid(), Guid.NewGuid(), days, start, end));
    }

    [Fact]
    public void Times_must_be_whole_minutes()
    {
        Assert.False(Schedule.IsValid(WeekDays.Monday, new TimeOnly(9, 0, 30), new TimeOnly(18, 0)));
    }

    [Fact]
    public void Scheduled_session_starts_now_ends_with_occurrence_and_keeps_origin()
    {
        var profile = Profile(paths: SteamPath);
        var occurrence = new ScheduleOccurrence(BrasiliaTime(2026, 11, 26, 9), BrasiliaTime(2026, 11, 26, 18));
        var now = BrasiliaTime(2026, 11, 26, 14);

        var session = FocusSession.StartScheduled(profile, ThursdayFriday.Id, occurrence, now);

        Assert.Equal(now, session.StartedAtUtc);
        Assert.Equal(occurrence.EndUtc, session.EndsAtUtc);
        Assert.Equal(new ScheduleOrigin(ThursdayFriday.Id, occurrence.StartUtc), session.Schedule);
        Assert.True(session.IsScheduled);
        Assert.Throws<ArgumentOutOfRangeException>(() => FocusSession.StartScheduled(profile, ThursdayFriday.Id, occurrence, BrasiliaTime(2026, 11, 26, 18)));
    }

    [Fact]
    public void Restored_session_may_last_up_to_25_hours()
    {
        var start = BrasiliaTime(2026, 11, 26, 9);
        var rules = new[] { Rule(SteamPath) };

        var session = FocusSession.Restore(Guid.NewGuid(), Guid.NewGuid(), "Noite", start, start.AddHours(24.5), rules, UnlockPolicy.Normal);

        Assert.Equal(TimeSpan.FromHours(24.5), session.Duration);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FocusSession.Restore(Guid.NewGuid(), Guid.NewGuid(), "Noite", start, start.AddHours(26), rules, UnlockPolicy.Normal));
    }
}
