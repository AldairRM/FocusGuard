using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.UnitTests.Domain;

public class FocusSessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static Profile WorkProfile(UnlockPolicy? policy = null) => TestData.Profile("Trabalho", policy, TestData.SteamPath);

    [Fact]
    public void Timer_session_stores_utc_start_and_end()
    {
        var localNow = new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.FromHours(-3));

        var session = FocusSession.StartTimer(WorkProfile(), TimeSpan.FromMinutes(5), localNow);

        Assert.Equal(TimeSpan.Zero, session.StartedAtUtc.Offset);
        Assert.Equal(Now, session.StartedAtUtc);
        Assert.Equal(Now.AddMinutes(5), session.EndsAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(5), session.Duration);
    }

    [Fact]
    public void Expiration_happens_exactly_at_end()
    {
        var session = FocusSession.StartTimer(WorkProfile(), TimeSpan.FromMinutes(5), Now);

        Assert.False(session.IsExpiredAt(Now.AddMinutes(5).AddTicks(-1)));
        Assert.True(session.IsExpiredAt(Now.AddMinutes(5)));
        Assert.True(session.IsExpiredAt(Now.AddHours(1)));
    }

    [Fact]
    public void Remaining_time_counts_down_and_never_goes_negative()
    {
        var session = FocusSession.StartTimer(WorkProfile(), TimeSpan.FromMinutes(5), Now);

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
        Assert.Throws<ArgumentOutOfRangeException>(() => FocusSession.StartTimer(WorkProfile(), TimeSpan.FromSeconds(seconds), Now));
    }

    [Fact]
    public void Session_requires_at_least_one_rule()
    {
        Assert.Throws<ArgumentException>(() => FocusSession.StartTimer(TestData.Profile("Vazio"), TimeSpan.FromMinutes(5), Now));
    }

    [Fact]
    public void Session_keeps_a_snapshot_of_profile_rules_and_policy()
    {
        var profile = WorkProfile(UnlockPolicy.Create(UnlockLevel.Strict));
        var session = FocusSession.StartTimer(profile, TimeSpan.FromMinutes(5), Now);

        // Perfis são imutáveis; "editar" gera outro objeto, que não afeta a sessão.
        _ = profile.WithRules([]).WithUnlockPolicy(UnlockPolicy.Normal);

        Assert.NotNull(session.Rules.Match(TestData.SteamPath));
        Assert.Equal(UnlockLevel.Strict, session.UnlockPolicy.Level);
        Assert.Equal(profile.Id, session.ProfileId);
        Assert.Equal("Trabalho", session.ProfileName);
    }

    [Fact]
    public void Restore_keeps_original_times()
    {
        var id = Guid.NewGuid();
        var rule = TestData.Rule(TestData.SteamPath);

        var session = FocusSession.Restore(id, Guid.NewGuid(), "Estudos", Now, Now.AddMinutes(25), [rule], UnlockPolicy.Normal);

        Assert.Equal(id, session.Id);
        Assert.Equal(Now.AddMinutes(25), session.EndsAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(15), session.RemainingAt(Now.AddMinutes(10)));
    }

    [Fact]
    public void Restore_rejects_invalid_ranges()
    {
        var rule = TestData.Rule(TestData.SteamPath);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FocusSession.Restore(Guid.NewGuid(), Guid.NewGuid(), "X", Now, Now, [rule], UnlockPolicy.Normal));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FocusSession.Restore(Guid.NewGuid(), Guid.NewGuid(), "X", Now, Now.AddDays(2), [rule], UnlockPolicy.Normal));
    }

    [Fact]
    public void Clock_moved_before_start_never_extends_beyond_original_duration()
    {
        var session = FocusSession.StartTimer(WorkProfile(), TimeSpan.FromMinutes(30), Now);
        var clockMovedBack = Now.AddDays(-30);

        var corrected = session.WithClockCorrection(clockMovedBack);

        Assert.Equal(TimeSpan.FromMinutes(30), corrected.RemainingAt(clockMovedBack));
        Assert.Equal(session.Id, corrected.Id);
        Assert.Same(session, session.WithClockCorrection(Now.AddMinutes(1)));
    }
}
