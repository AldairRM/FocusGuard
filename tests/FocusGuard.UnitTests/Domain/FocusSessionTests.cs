using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.UnitTests.Domain;

public class FocusSessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly ApplicationRule[] Rules =
        [new(Guid.NewGuid(), ExecutablePath.Create(@"C:\Games\Steam\steam.exe"), "Steam")];

    [Fact]
    public void Timer_session_stores_utc_start_and_end()
    {
        var localNow = new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.FromHours(-3));

        var session = FocusSession.StartTimer(Rules, TimeSpan.FromMinutes(5), localNow);

        Assert.Equal(TimeSpan.Zero, session.StartedAtUtc.Offset);
        Assert.Equal(Now, session.StartedAtUtc);
        Assert.Equal(Now.AddMinutes(5), session.EndsAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(5), session.Duration);
    }

    [Fact]
    public void Expiration_happens_exactly_at_end()
    {
        var session = FocusSession.StartTimer(Rules, TimeSpan.FromMinutes(5), Now);

        Assert.False(session.IsExpiredAt(Now.AddMinutes(5).AddTicks(-1)));
        Assert.True(session.IsExpiredAt(Now.AddMinutes(5)));
        Assert.True(session.IsExpiredAt(Now.AddHours(1)));
    }

    [Fact]
    public void Remaining_time_counts_down_and_never_goes_negative()
    {
        var session = FocusSession.StartTimer(Rules, TimeSpan.FromMinutes(5), Now);

        Assert.Equal(TimeSpan.FromMinutes(5), session.RemainingAt(Now));
        Assert.Equal(TimeSpan.FromSeconds(30), session.RemainingAt(Now.AddSeconds(270)));
        Assert.Equal(TimeSpan.Zero, session.RemainingAt(Now.AddMinutes(10)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(24 * 60 * 60 + 1)]
    public void Invalid_durations_are_rejected(int seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FocusSession.StartTimer(Rules, TimeSpan.FromSeconds(seconds), Now));
    }

    [Fact]
    public void Session_requires_at_least_one_rule()
    {
        Assert.Throws<ArgumentException>(() => FocusSession.StartTimer([], TimeSpan.FromMinutes(5), Now));
    }

    [Fact]
    public void Session_keeps_a_snapshot_of_the_rules()
    {
        var rules = new List<ApplicationRule>(Rules);
        var session = FocusSession.StartTimer(rules, TimeSpan.FromMinutes(5), Now);

        rules.Clear();

        Assert.NotNull(session.Rules.Match(@"C:\Games\Steam\steam.exe"));
    }
}
