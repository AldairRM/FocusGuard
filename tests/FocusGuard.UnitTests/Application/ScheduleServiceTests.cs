using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static FocusGuard.UnitTests.TestData;

namespace FocusGuard.UnitTests.Application;

public sealed class ScheduleServiceTests : IDisposable
{
    private static readonly TimeOnly Nine = new(9, 0);
    private static readonly TimeOnly Six = new(18, 0);

    private readonly FakeTimeProvider _time = new(BrasiliaTime(2026, 11, 25, 20));
    private readonly InMemoryProfileRepository _profiles = new();
    private readonly InMemoryScheduleRepository _schedules = new();
    private readonly BlockingEngine _engine;
    private readonly FocusService _focus;
    private readonly ScheduleService _service;
    private int _changes;

    public ScheduleServiceTests()
    {
        _engine = new BlockingEngine(new FakeProcessMonitor(), new FakeProcessController(), _time, NullLogger<BlockingEngine>.Instance);
        _focus = new FocusService(
            _engine, _profiles, new InMemorySessionRepository(), _time,
            new UnlockOptions { PasswordHashIterations = FastIterations }, NullLogger<FocusService>.Instance);
        _service = new ScheduleService(_schedules, _profiles, _engine, NullLogger<ScheduleService>.Instance);
        _service.SchedulesChanged += (_, _) => _changes++;
    }

    public void Dispose()
    {
        _focus.Dispose();
        _engine.Dispose();
    }

    private Guid AddProfile(UnlockLevel level = UnlockLevel.Normal)
    {
        var profile = Profile("Trabalho", UnlockPolicy.Create(level), SteamPath);
        _profiles.Add(profile);
        return profile.Id;
    }

    [Fact]
    public void Add_update_toggle_and_delete()
    {
        var profileId = AddProfile();

        var created = _service.Add(profileId, WeekDays.Thursday | WeekDays.Friday, Nine, Six).Schedule!;
        Assert.Equal(created.Id, Assert.Single(_service.GetForProfile(profileId)).Id);

        var updated = _service.Update(created.Id, WeekDays.Monday, new TimeOnly(8, 0), new TimeOnly(12, 30), isEnabled: true).Schedule!;
        Assert.Equal(WeekDays.Monday, updated.Days);
        Assert.Equal(new TimeOnly(12, 30), _schedules.Find(created.Id)!.End);

        Assert.False(_service.SetEnabled(created.Id, false).Schedule!.IsEnabled);
        Assert.True(_service.Delete(created.Id).Succeeded);
        Assert.Empty(_service.GetAll());
        Assert.Equal(4, _changes);
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        var profileId = AddProfile();

        Assert.Equal(ScheduleError.NoDays, _service.Add(profileId, WeekDays.None, Nine, Six).Error);
        Assert.Equal(ScheduleError.InvalidTimes, _service.Add(profileId, WeekDays.Monday, Nine, Nine).Error);
        Assert.Equal(ScheduleError.ProfileNotFound, _service.Add(Guid.NewGuid(), WeekDays.Monday, Nine, Six).Error);
        Assert.Equal(ScheduleError.NotFound, _service.Update(Guid.NewGuid(), WeekDays.Monday, Nine, Six, true).Error);
        Assert.Equal(ScheduleError.NotFound, _service.Delete(Guid.NewGuid()).Error);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public void Strict_session_blocks_weakening_routines_but_allows_new_ones()
    {
        var profileId = AddProfile(UnlockLevel.Strict);
        var schedule = _service.Add(profileId, WeekDays.Thursday, Nine, Six).Schedule!;
        Assert.True(_focus.StartTimerSession(profileId, TimeSpan.FromMinutes(30)).Succeeded);

        Assert.Equal(ScheduleError.BlockedByStrictSession, _service.Update(schedule.Id, WeekDays.Thursday, Nine, new TimeOnly(10, 0), true).Error);
        Assert.Equal(ScheduleError.BlockedByStrictSession, _service.SetEnabled(schedule.Id, false).Error);
        Assert.Equal(ScheduleError.BlockedByStrictSession, _service.Delete(schedule.Id).Error);
        Assert.True(_service.Add(profileId, WeekDays.Saturday, Nine, Six).Succeeded);

        _time.Advance(TimeSpan.FromMinutes(30));

        Assert.True(_service.Delete(schedule.Id).Succeeded);
    }

    [Fact]
    public void Non_strict_session_allows_editing_routines()
    {
        var profileId = AddProfile(UnlockLevel.Hard);
        var schedule = _service.Add(profileId, WeekDays.Thursday, Nine, Six).Schedule!;
        Assert.True(_focus.StartTimerSession(profileId, TimeSpan.FromMinutes(30)).Succeeded);

        Assert.True(_service.SetEnabled(schedule.Id, false).Succeeded);
    }
}
