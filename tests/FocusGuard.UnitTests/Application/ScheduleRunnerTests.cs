using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static FocusGuard.UnitTests.TestData;

namespace FocusGuard.UnitTests.Application;

public sealed class ScheduleRunnerTests : IDisposable
{
    private static readonly TimeOnly Nine = new(9, 0);
    private static readonly TimeOnly Six = new(18, 0);

    // Quarta-feira, 25/11/2026, 20:00 em Brasília.
    private readonly FakeTimeProvider _time = new(BrasiliaTime(2026, 11, 25, 20));
    private readonly FakeProcessMonitor _monitor = new();
    private readonly FakeProcessController _processes = new();
    private readonly InMemoryProfileRepository _profiles = new();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly InMemoryScheduleRepository _scheduleStore = new();
    private readonly UnlockOptions _options = new() { PasswordHashIterations = FastIterations };
    private readonly List<FocusSession> _started = [];
    private Services _services;

    public ScheduleRunnerTests()
    {
        _time.SetLocalTimeZone(Brasilia);
        _services = CreateServices();
    }

    public void Dispose() => _services.Dispose();

    private Services CreateServices()
    {
        var engine = new BlockingEngine(_monitor, _processes, _time, NullLogger<BlockingEngine>.Instance);
        var focus = new FocusService(engine, _profiles, _sessions, _time, _options, NullLogger<FocusService>.Instance);
        var profiles = new ProfileService(
            _profiles, new RuleRegistrationService(new FakeExecutableResolver(), []), engine, _processes, _options, NullLogger<ProfileService>.Instance);
        var schedules = new ScheduleService(_scheduleStore, _profiles, engine, NullLogger<ScheduleService>.Instance);
        var runner = new ScheduleRunner(focus, schedules, profiles, _time, new ScheduleRunnerOptions(), NullLogger<ScheduleRunner>.Instance);
        runner.ScheduledSessionStarted += (_, e) => _started.Add(e.Session);
        return new Services(engine, focus, schedules, runner);
    }

    /// <summary>Simula fechar o FocusGuard (ou reiniciar o PC) e abrir de novo com os mesmos dados.</summary>
    private void Restart(TimeSpan downtime)
    {
        _services.Dispose();
        _time.Advance(downtime);
        _services = CreateServices();
        _services.Focus.RestoreSessions();
        _services.Runner.Start();
    }

    private Profile AddProfile(UnlockPolicy? policy = null, string name = "Trabalho")
    {
        var profile = Profile(name, policy, SteamPath);
        _profiles.Add(profile);
        return profile;
    }

    private Schedule AddSchedule(Profile profile, WeekDays days = WeekDays.Thursday | WeekDays.Friday, TimeOnly? start = null, TimeOnly? end = null)
    {
        var result = _services.Schedules.Add(profile.Id, days, start ?? Nine, end ?? Six);
        Assert.True(result.Succeeded, result.Error.ToString());
        return result.Schedule!;
    }

    private void AdvanceTo(DateTimeOffset target) => _time.Advance(target - _time.GetUtcNow());

    private FocusSession? ActiveSession(Profile profile) => _services.Focus.FindActiveSessionForProfile(profile.Id);

    [Fact]
    public void Routine_blocks_from_start_until_end_on_selected_days()
    {
        var profile = AddProfile();
        var schedule = AddSchedule(profile);
        _services.Runner.Start();
        Assert.Null(ActiveSession(profile));

        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));

        var session = Assert.Single(_started);
        Assert.Equal(session, ActiveSession(profile));
        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), session.EndsAtUtc);
        Assert.Equal(new ScheduleOrigin(schedule.Id, BrasiliaTime(2026, 11, 26, 9)), session.Schedule);

        _processes.Add(100, SteamPath);
        _monitor.RaiseStarted(100, "steam.exe", SteamPath);
        Assert.Contains(100, _processes.Terminated);

        AdvanceTo(BrasiliaTime(2026, 11, 26, 18));
        Assert.Null(ActiveSession(profile));
        Assert.Equal(SessionEndReason.Expired, _sessions.Ended[session.Id].Reason);

        AdvanceTo(BrasiliaTime(2026, 11, 27, 9)); // sexta
        Assert.Equal(2, _started.Count);
        Assert.NotNull(ActiveSession(profile));

        AdvanceTo(BrasiliaTime(2026, 11, 28, 12)); // sábado
        Assert.Null(ActiveSession(profile));
        Assert.Equal(2, _started.Count);
    }

    [Fact]
    public void Opening_the_app_during_a_routine_blocks_for_the_rest_of_it()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        AdvanceTo(BrasiliaTime(2026, 11, 26, 14));

        _services.Runner.Start();

        var session = ActiveSession(profile)!;
        Assert.Equal(BrasiliaTime(2026, 11, 26, 14), session.StartedAtUtc);
        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), session.EndsAtUtc);
    }

    [Fact]
    public void Ending_a_routine_early_does_not_restart_the_same_occurrence()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();
        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));

        Assert.True(_services.Focus.TryEndSession(ActiveSession(profile)!.Id).Succeeded);

        AdvanceTo(BrasiliaTime(2026, 11, 26, 12));
        Assert.Null(ActiveSession(profile));

        AdvanceTo(BrasiliaTime(2026, 11, 27, 9));
        Assert.NotNull(ActiveSession(profile));
    }

    [Fact]
    public void Early_end_respects_the_profile_unlock_level()
    {
        var profile = AddProfile(UnlockPolicy.Create(UnlockLevel.Strict));
        AddSchedule(profile);
        _services.Runner.Start();
        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));

        var result = _services.Focus.TryEndSession(ActiveSession(profile)!.Id);

        Assert.Equal(EndSessionStatus.NotAllowed, result.Status);
        Assert.NotNull(ActiveSession(profile));
    }

    [Fact]
    public void Restart_restores_the_routine_session_without_duplicating_it()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();
        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));
        var session = ActiveSession(profile)!;

        Restart(TimeSpan.FromHours(2));

        var restored = Assert.Single(_services.Focus.ActiveSessions);
        Assert.Equal(session.Id, restored.Id);
        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), restored.EndsAtUtc);
        Assert.Single(_sessions.GetUnfinished());
    }

    [Fact]
    public void Routine_ended_early_stays_ended_after_restart()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();
        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));
        _services.Focus.TryEndSession(ActiveSession(profile)!.Id);

        Restart(TimeSpan.FromMinutes(30));

        Assert.Null(ActiveSession(profile));
    }

    [Fact]
    public void App_closed_through_the_whole_routine_starts_nothing_afterwards()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();

        Restart(TimeSpan.FromHours(23)); // quarta 20:00 → quinta 19:00

        Assert.Null(ActiveSession(profile));
        Assert.Empty(_started);
    }

    [Fact]
    public void Manual_session_running_when_routine_starts_hands_over_to_the_routine()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();
        AdvanceTo(BrasiliaTime(2026, 11, 26, 8, 30));
        var manual = _services.Focus.StartTimerSession(profile.Id, TimeSpan.FromHours(1)).Session!;

        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));
        Assert.Equal(manual.Id, ActiveSession(profile)!.Id);
        Assert.Empty(_started);

        AdvanceTo(BrasiliaTime(2026, 11, 26, 9, 30));

        var routine = ActiveSession(profile)!;
        Assert.NotEqual(manual.Id, routine.Id);
        Assert.True(routine.IsScheduled);
        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), routine.EndsAtUtc);
    }

    [Fact]
    public void Manual_start_during_a_routine_is_refused_for_the_same_profile()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();
        AdvanceTo(BrasiliaTime(2026, 11, 26, 10));

        Assert.Equal(StartSessionError.AlreadyActive, _services.Focus.StartTimerSession(profile.Id, TimeSpan.FromMinutes(5)).Error);
    }

    [Fact]
    public void Back_to_back_routines_block_without_a_gap()
    {
        var profile = AddProfile();
        AddSchedule(profile, WeekDays.Thursday, Nine, new TimeOnly(12, 0));
        AddSchedule(profile, WeekDays.Thursday, new TimeOnly(12, 0), Six);
        _services.Runner.Start();

        AdvanceTo(BrasiliaTime(2026, 11, 26, 9));
        Assert.Equal(BrasiliaTime(2026, 11, 26, 12), ActiveSession(profile)!.EndsAtUtc);

        AdvanceTo(BrasiliaTime(2026, 11, 26, 12));

        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), ActiveSession(profile)!.EndsAtUtc);
        Assert.Equal(2, _started.Count);
    }

    [Fact]
    public void Overnight_routine_ends_the_next_morning()
    {
        var profile = AddProfile(name: "Hora de dormir");
        AddSchedule(profile, WeekDays.Wednesday, new TimeOnly(22, 0), new TimeOnly(6, 0));
        _services.Runner.Start();

        AdvanceTo(BrasiliaTime(2026, 11, 25, 22));
        Assert.Equal(BrasiliaTime(2026, 11, 26, 6), ActiveSession(profile)!.EndsAtUtc);

        AdvanceTo(BrasiliaTime(2026, 11, 26, 6));
        Assert.Null(ActiveSession(profile));
    }

    [Fact]
    public void Disabled_routine_does_not_start_and_enabling_it_mid_window_does()
    {
        var profile = AddProfile();
        var schedule = AddSchedule(profile);
        Assert.True(_services.Schedules.SetEnabled(schedule.Id, false).Succeeded);
        _services.Runner.Start();

        AdvanceTo(BrasiliaTime(2026, 11, 26, 10));
        Assert.Null(ActiveSession(profile));

        Assert.True(_services.Schedules.SetEnabled(schedule.Id, true).Succeeded);
        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), ActiveSession(profile)!.EndsAtUtc);
    }

    [Fact]
    public void Routine_of_profile_without_programs_is_skipped()
    {
        var empty = Profile("Vazio");
        _profiles.Add(empty);
        AddSchedule(empty);
        _services.Runner.Start();

        AdvanceTo(BrasiliaTime(2026, 11, 26, 10));

        Assert.Empty(_services.Focus.ActiveSessions);
    }

    [Fact]
    public void Routines_of_different_profiles_combine_blocks()
    {
        var work = AddProfile();
        var study = Profile("Estudos", null, SteamPath, DiscordPath);
        _profiles.Add(study);
        AddSchedule(work, WeekDays.Thursday, Nine, new TimeOnly(10, 0));
        AddSchedule(study, WeekDays.Thursday, Nine, Six);
        _services.Runner.Start();

        AdvanceTo(BrasiliaTime(2026, 11, 26, 10));

        Assert.Null(ActiveSession(work));
        _processes.Add(200, SteamPath);
        _monitor.RaiseStarted(200, "steam.exe", SteamPath);
        Assert.Contains(200, _processes.Terminated); // ainda exigido pela rotina de Estudos
    }

    [Fact]
    public void Clock_jump_into_a_routine_starts_it()
    {
        var profile = AddProfile();
        AddSchedule(profile);
        _services.Runner.Start();

        // Relógio salta para dentro da rotina (suspensão, ajuste manual): a próxima verificação
        // (no máximo 1 min depois) encontra a ocorrência em andamento.
        _time.SetUtcNow(BrasiliaTime(2026, 11, 26, 10));

        Assert.Equal(BrasiliaTime(2026, 11, 26, 18), ActiveSession(profile)!.EndsAtUtc);
    }

    private sealed record Services(BlockingEngine Engine, FocusService Focus, ScheduleService Schedules, ScheduleRunner Runner) : IDisposable
    {
        public void Dispose()
        {
            Runner.Dispose();
            Focus.Dispose();
            Engine.Dispose();
        }
    }
}
