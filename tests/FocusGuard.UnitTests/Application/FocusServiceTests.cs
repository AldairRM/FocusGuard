using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FocusGuard.UnitTests.Application;

public sealed class FocusServiceTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessMonitor _monitor = new();
    private readonly FakeProcessController _processes = new();
    private readonly InMemoryProfileRepository _profiles = new();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly UnlockOptions _options = new() { PasswordHashIterations = TestData.FastIterations };
    private BlockingEngine _engine;
    private FocusService _service;

    public FocusServiceTests()
    {
        (_engine, _service) = CreateServices();
    }

    public void Dispose()
    {
        _service.Dispose();
        _engine.Dispose();
    }

    private (BlockingEngine, FocusService) CreateServices()
    {
        var engine = new BlockingEngine(_monitor, _processes, _time, NullLogger<BlockingEngine>.Instance);
        var service = new FocusService(engine, _profiles, _sessions, _time, _options, NullLogger<FocusService>.Instance);
        return (engine, service);
    }

    /// <summary>Simula fechar o app (ou reiniciar o PC) e abrir de novo com o mesmo armazenamento.</summary>
    private void Restart(TimeSpan downtime)
    {
        _service.Dispose();
        _engine.Dispose();
        _time.Advance(downtime);
        (_engine, _service) = CreateServices();
    }

    private Profile AddProfile(UnlockPolicy? policy = null, string name = "Trabalho", params string[] paths)
    {
        var profile = TestData.Profile(name, policy, paths.Length == 0 ? [TestData.SteamPath] : paths);
        _profiles.Add(profile);
        return profile;
    }

    private FocusSession Start(Profile profile, int minutes = 30)
    {
        var result = _service.StartTimerSession(profile.Id, TimeSpan.FromMinutes(minutes));
        Assert.True(result.Succeeded, result.Error.ToString());
        return result.Session!;
    }

    [Fact]
    public void Session_is_persisted_and_ended_on_expiry()
    {
        var session = Start(AddProfile(), minutes: 5);

        Assert.Single(_sessions.GetUnfinished());

        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Empty(_service.ActiveSessions);
        Assert.Equal(SessionEndReason.Expired, _sessions.Ended[session.Id].Reason);
    }

    [Fact]
    public void Start_validates_profile_rules_duration_and_duplicates()
    {
        var empty = TestData.Profile("Vazio");
        _profiles.Add(empty);
        var work = AddProfile();

        Assert.Equal(StartSessionError.ProfileNotFound, _service.StartTimerSession(Guid.NewGuid(), TimeSpan.FromMinutes(5)).Error);
        Assert.Equal(StartSessionError.NoRules, _service.StartTimerSession(empty.Id, TimeSpan.FromMinutes(5)).Error);
        Assert.Equal(StartSessionError.InvalidDuration, _service.StartTimerSession(work.Id, TimeSpan.Zero).Error);
        Assert.Equal(StartSessionError.InvalidDuration, _service.StartTimerSession(work.Id, TimeSpan.FromHours(25)).Error);

        Start(work);
        Assert.Equal(StartSessionError.AlreadyActive, _service.StartTimerSession(work.Id, TimeSpan.FromMinutes(5)).Error);
    }

    [Fact]
    public void Sessions_of_different_profiles_run_simultaneously()
    {
        Start(AddProfile(name: "Trabalho", paths: TestData.SteamPath));
        Start(AddProfile(name: "Estudos", paths: TestData.DiscordPath));

        Assert.Equal(2, _service.ActiveSessions.Count);
    }

    [Fact]
    public void Restart_restores_session_without_resetting_duration()
    {
        var session = Start(AddProfile(), minutes: 30);

        Restart(TimeSpan.FromMinutes(10));
        var restored = _service.RestoreSessions();

        var active = Assert.Single(restored);
        Assert.Equal(session.Id, active.Id);
        Assert.Equal(session.EndsAtUtc, active.EndsAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(20), active.RemainingAt(_time.GetUtcNow()));

        // O bloqueio volta a valer, inclusive para processos abertos enquanto o app estava fechado.
        _processes.Add(10, TestData.SteamPath);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal([10], _processes.Terminated);
    }

    [Fact]
    public void Session_that_expired_while_closed_is_marked_and_not_restored()
    {
        var session = Start(AddProfile(), minutes: 5);

        Restart(TimeSpan.FromMinutes(6));

        Assert.Empty(_service.RestoreSessions());
        Assert.Equal(SessionEndReason.Expired, _sessions.Ended[session.Id].Reason);
        Assert.False(_monitor.IsRunning);
    }

    [Fact]
    public void Closing_the_app_does_not_mark_sessions_as_ended()
    {
        Start(AddProfile());

        Restart(TimeSpan.Zero);

        Assert.Empty(_sessions.Ended);
        Assert.Single(_sessions.GetUnfinished());
    }

    [Fact]
    public void Restored_session_keeps_snapshot_even_if_profile_was_edited()
    {
        var profile = AddProfile(UnlockPolicy.Create(UnlockLevel.Strict));
        Start(profile);

        Restart(TimeSpan.FromMinutes(1));
        _profiles.Update(profile.WithUnlockPolicy(UnlockPolicy.Normal));
        var restored = Assert.Single(_service.RestoreSessions());

        Assert.Equal(UnlockLevel.Strict, restored.UnlockPolicy.Level);
        Assert.Equal(EndSessionStatus.NotAllowed, _service.TryEndSession(restored.Id).Status);
    }

    [Fact]
    public void Normal_level_ends_immediately_and_is_persisted()
    {
        var session = Start(AddProfile());

        Assert.Equal(EndSessionStatus.Ended, _service.TryEndSession(session.Id).Status);

        Assert.Empty(_service.ActiveSessions);
        Assert.Equal(SessionEndReason.EndedByUser, _sessions.Ended[session.Id].Reason);
        Assert.Equal(EndSessionStatus.SessionNotFound, _service.TryEndSession(session.Id).Status);
    }

    [Fact]
    public void Moderate_level_requires_waiting_60_seconds_after_request()
    {
        var session = Start(AddProfile(UnlockPolicy.Create(UnlockLevel.Moderate)));

        Assert.Equal(EndSessionStatus.ChallengeRequired, _service.TryEndSession(session.Id).Status);

        var challenge = _service.RequestUnlock(session.Id)!;
        Assert.Equal(_time.GetUtcNow().AddSeconds(60), challenge.AvailableAtUtc);

        _time.Advance(TimeSpan.FromSeconds(59));
        var early = _service.TryEndSession(session.Id);
        Assert.Equal(EndSessionStatus.WaitRequired, early.Status);
        Assert.Equal(challenge.AvailableAtUtc, early.RetryAtUtc);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(EndSessionStatus.Ended, _service.TryEndSession(session.Id).Status);
    }

    [Fact]
    public void Moderate_confirmation_window_expires()
    {
        var session = Start(AddProfile(UnlockPolicy.Create(UnlockLevel.Moderate)));
        _service.RequestUnlock(session.Id);

        _time.Advance(TimeSpan.FromSeconds(60) + _options.ModerateConfirmationWindow + TimeSpan.FromSeconds(1));

        Assert.Equal(EndSessionStatus.ChallengeRequired, _service.TryEndSession(session.Id).Status);
        Assert.Single(_service.ActiveSessions);
    }

    [Fact]
    public void Hard_level_requires_typing_the_exact_300_character_text()
    {
        var session = Start(AddProfile(UnlockPolicy.Create(UnlockLevel.Hard)));

        Assert.Equal(EndSessionStatus.ChallengeRequired, _service.TryEndSession(session.Id, "qualquer").Status);

        var text = _service.RequestUnlock(session.Id)!.TextToType!;
        Assert.Equal(300, text.Length);

        Assert.Equal(EndSessionStatus.WrongResponse, _service.TryEndSession(session.Id, text[..299]).Status);
        Assert.Equal(EndSessionStatus.WrongResponse, _service.TryEndSession(session.Id, text.ToUpperInvariant()).Status);
        Assert.Single(_service.ActiveSessions);

        Assert.Equal(EndSessionStatus.Ended, _service.TryEndSession(session.Id, text).Status);
    }

    [Fact]
    public void Hard_level_generates_a_new_text_on_each_request()
    {
        var session = Start(AddProfile(UnlockPolicy.Create(UnlockLevel.Hard)));

        var first = _service.RequestUnlock(session.Id)!.TextToType!;
        var second = _service.RequestUnlock(session.Id)!.TextToType!;

        Assert.NotEqual(first, second);
        Assert.Equal(EndSessionStatus.WrongResponse, _service.TryEndSession(session.Id, first).Status);
    }

    [Fact]
    public void Challenge_text_has_exact_length_without_edge_spaces()
    {
        var text = FocusService.GenerateChallengeText(300);

        Assert.Equal(300, text.Length);
        Assert.NotEqual(' ', text[0]);
        Assert.NotEqual(' ', text[^1]);
        Assert.DoesNotContain("  ", text, StringComparison.Ordinal);
        Assert.All(text, c => Assert.True(c == ' ' || char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)));
    }

    [Fact]
    public void Protected_level_requires_the_password()
    {
        var session = Start(AddProfile(TestData.Protected("segredo123")));

        Assert.Equal(EndSessionStatus.WrongResponse, _service.TryEndSession(session.Id, "errada").Status);
        Assert.Equal(EndSessionStatus.WrongResponse, _service.TryEndSession(session.Id).Status);
        Assert.Single(_service.ActiveSessions);

        Assert.Equal(EndSessionStatus.Ended, _service.TryEndSession(session.Id, "segredo123").Status);
    }

    [Fact]
    public void Protected_level_locks_out_after_repeated_wrong_passwords()
    {
        var session = Start(AddProfile(TestData.Protected("segredo123")));

        for (var i = 0; i < _options.MaxPasswordAttempts - 1; i++)
        {
            Assert.Equal(EndSessionStatus.WrongResponse, _service.TryEndSession(session.Id, "errada").Status);
        }

        var locked = _service.TryEndSession(session.Id, "errada");
        Assert.Equal(EndSessionStatus.TooManyAttempts, locked.Status);
        Assert.Equal(_time.GetUtcNow() + _options.PasswordLockout, locked.RetryAtUtc);

        // Nem a senha certa é aceita durante o bloqueio temporário.
        Assert.Equal(EndSessionStatus.TooManyAttempts, _service.TryEndSession(session.Id, "segredo123").Status);

        _time.Advance(_options.PasswordLockout);
        Assert.Equal(EndSessionStatus.Ended, _service.TryEndSession(session.Id, "segredo123").Status);
    }

    [Fact]
    public void Strict_level_cannot_be_ended_early_but_expires_normally()
    {
        var session = Start(AddProfile(UnlockPolicy.Create(UnlockLevel.Strict)), minutes: 10);

        var result = _service.TryEndSession(session.Id, "qualquer coisa");
        Assert.Equal(EndSessionStatus.NotAllowed, result.Status);
        Assert.Equal(session.EndsAtUtc, result.RetryAtUtc);
        Assert.Equal(UnlockLevel.Strict, _service.RequestUnlock(session.Id)!.Level);
        Assert.Single(_service.ActiveSessions);

        _time.Advance(TimeSpan.FromMinutes(10));

        Assert.Empty(_service.ActiveSessions);
        Assert.Equal(SessionEndReason.Expired, _sessions.Ended[session.Id].Reason);
    }

    [Fact]
    public void Ending_one_session_does_not_release_rules_of_another()
    {
        var moderate = Start(AddProfile(UnlockPolicy.Normal, "Trabalho", TestData.SteamPath, TestData.DiscordPath));
        Start(AddProfile(UnlockPolicy.Create(UnlockLevel.Strict), "Estudos", TestData.SteamPath));

        Assert.True(_service.TryEndSession(moderate.Id).Succeeded);

        _processes.Add(20, TestData.SteamPath);
        _processes.Add(21, TestData.DiscordPath);
        _monitor.RaiseStarted(20, "steam.exe", TestData.SteamPath);
        _monitor.RaiseStarted(21, "discord.exe", TestData.DiscordPath);

        Assert.Equal([20], _processes.Terminated);
    }

    [Fact]
    public void Storage_failure_on_start_does_not_start_blocking()
    {
        var profile = AddProfile();
        _sessions.FailWrites = true;

        Assert.Throws<FocusGuard.Application.Persistence.StorageException>(() =>
            _service.StartTimerSession(profile.Id, TimeSpan.FromMinutes(5)));

        Assert.Empty(_service.ActiveSessions);
        Assert.False(_monitor.IsRunning);
    }

    [Fact]
    public void State_changes_are_notified_for_sessions()
    {
        var notifications = 0;
        _service.StateChanged += (_, _) => notifications++;

        var session = Start(AddProfile());
        _service.TryEndSession(session.Id);

        Assert.Equal(2, notifications);
    }
}
