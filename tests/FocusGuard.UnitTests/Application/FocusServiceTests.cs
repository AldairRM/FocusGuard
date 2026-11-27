using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Rules;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FocusGuard.UnitTests.Application;

public sealed class FocusServiceTests : IDisposable
{
    private const string SteamExe = @"C:\Games\Steam\steam.exe";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeExecutableResolver _resolver = new();
    private readonly BlockingEngine _engine;
    private readonly FocusService _service;

    public FocusServiceTests()
    {
        _resolver.Files.Add(SteamExe);
        _engine = new BlockingEngine(new FakeProcessMonitor(), new FakeProcessController(), _time, NullLogger<BlockingEngine>.Instance);
        _service = new FocusService(_engine, new RuleRegistrationService(_resolver, []), _time, NullLogger<FocusService>.Instance);
    }

    public void Dispose()
    {
        _service.Dispose();
        _engine.Dispose();
    }

    [Fact]
    public void Duplicate_rule_is_reported_and_not_added_twice()
    {
        Assert.True(_service.AddRule(SteamExe).Succeeded);

        var again = _service.AddRule(@"c:\games\steam\STEAM.EXE");

        Assert.Equal(RuleRegistrationError.AlreadyRegistered, again.Error);
        Assert.Single(_service.Rules);
    }

    [Fact]
    public void Rules_are_locked_during_session_and_unlocked_after_expiry()
    {
        var rule = _service.AddRule(SteamExe).Rule!;
        _service.StartTimerSession(TimeSpan.FromMinutes(5));

        Assert.False(_service.RemoveRule(rule.Id));
        Assert.Equal(RuleRegistrationError.SessionActive, _service.AddRule(SteamExe).Error);
        Assert.Single(_service.Rules);

        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(_service.ActiveSession);
        Assert.True(_service.RemoveRule(rule.Id));
        Assert.Empty(_service.Rules);
    }

    [Fact]
    public void Remaining_time_follows_clock()
    {
        _service.AddRule(SteamExe);
        _service.StartTimerSession(TimeSpan.FromMinutes(5));

        _time.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(TimeSpan.FromMinutes(3), _service.RemainingTime);
    }

    [Fact]
    public void State_changes_are_notified_for_rules_and_sessions()
    {
        var notifications = 0;
        _service.StateChanged += (_, _) => notifications++;

        _service.AddRule(SteamExe);
        _service.StartTimerSession(TimeSpan.FromMinutes(1));
        _service.EndSession();

        Assert.Equal(3, notifications);
    }

    [Fact]
    public void Session_without_rules_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => _service.StartTimerSession(TimeSpan.FromMinutes(5)));
        Assert.Null(_service.ActiveSession);
    }
}
