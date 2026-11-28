using FocusGuard.Application.Blocking;
using FocusGuard.Application.Processes;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FocusGuard.UnitTests.Application;

public sealed class BlockingEngineTests : IDisposable
{
    private const string SteamPath = @"C:\Games\Steam\steam.exe";
    private const string OtherSteamPath = @"D:\Copies\steam.exe";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessMonitor _monitor = new();
    private readonly FakeProcessController _processes = new();
    private readonly BlockingEngine _engine;
    private readonly List<ProcessBlockedEventArgs> _blocked = [];
    private readonly List<SessionEndedEventArgs> _ended = [];

    public BlockingEngineTests()
    {
        _engine = new BlockingEngine(
            _monitor,
            _processes,
            _time,
            NullLogger<BlockingEngine>.Instance,
            new BlockingEngineOptions
            {
                ReconciliationInterval = TimeSpan.FromSeconds(30),
                FallbackPollingInterval = TimeSpan.FromSeconds(3),
            });
        _engine.ProcessBlocked += (_, e) => _blocked.Add(e);
        _engine.SessionEnded += (_, e) => _ended.Add(e);
    }

    public void Dispose() => _engine.Dispose();

    private FocusSession StartSession(TimeSpan? duration = null, params string[] paths)
    {
        var profile = paths.Length == 0
            ? new Profile(Guid.NewGuid(), "Trabalho", UnlockPolicy.Normal, [new ApplicationRule(Guid.NewGuid(), ExecutablePath.Create(SteamPath), "Steam")])
            : TestData.Profile("Perfil " + Guid.NewGuid().ToString("N")[..6], null, paths);
        var session = FocusSession.StartTimer(profile, duration ?? TimeSpan.FromMinutes(5), _time.GetUtcNow());
        _engine.Start(session);
        return session;
    }

    [Fact]
    public void Terminates_matching_processes_already_running_at_start()
    {
        _processes.Add(100, SteamPath);
        _processes.Add(101, @"C:\Tools\editor.exe");

        StartSession();

        Assert.Equal([100], _processes.Terminated);
        Assert.True(_processes.IsRunning(101));
        var blocked = Assert.Single(_blocked);
        Assert.Equal(TerminationResult.Terminated, blocked.Result);
        Assert.Equal("Steam", blocked.Rule.DisplayName);
    }

    [Fact]
    public void Terminates_new_matching_process_reported_by_monitor()
    {
        StartSession();
        Assert.True(_monitor.IsRunning);

        _processes.Add(200, SteamPath);
        _monitor.RaiseStarted(200, "steam.exe", SteamPath);

        Assert.Equal([200], _processes.Terminated);
    }

    [Fact]
    public void Looks_up_path_when_event_has_only_the_name()
    {
        StartSession();

        _processes.Add(201, SteamPath);
        _monitor.RaiseStarted(201, "steam.exe", path: null);

        Assert.Equal([201], _processes.Terminated);
    }

    [Fact]
    public void Never_terminates_same_name_from_another_path()
    {
        StartSession();

        _processes.Add(300, OtherSteamPath);
        _monitor.RaiseStarted(300, "steam.exe", OtherSteamPath);
        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.Empty(_processes.Terminated);
        Assert.Empty(_blocked);
    }

    [Fact]
    public void Never_terminates_process_without_confirmed_path()
    {
        _processes.Add(301, path: null, name: "steam");

        StartSession();
        _monitor.RaiseStarted(301, "steam.exe", path: null);

        Assert.Equal(0, _processes.TerminateAttempts);
    }

    [Fact]
    public void Ignores_non_candidate_names_without_querying_path()
    {
        StartSession();

        _processes.Add(302, @"C:\Tools\editor.exe");
        _monitor.RaiseStarted(302, "editor.exe", @"C:\Tools\editor.exe");

        Assert.Equal(0, _processes.TerminateAttempts);
    }

    [Fact]
    public void Expires_at_end_time_and_stops_blocking()
    {
        var session = StartSession(TimeSpan.FromMinutes(5));

        _time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Single(_engine.ActiveSessions);
        Assert.Empty(_ended);

        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Empty(_engine.ActiveSessions);
        var ended = Assert.Single(_ended);
        Assert.Equal(SessionEndReason.Expired, ended.Reason);
        Assert.Equal(session.Id, ended.Session.Id);
        Assert.False(_monitor.IsRunning);

        // Depois da expiração o programa abre normalmente, inclusive na varredura.
        _processes.Add(400, SteamPath);
        _monitor.RaiseStarted(400, "steam.exe", SteamPath);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_processes.IsRunning(400));
    }

    [Fact]
    public void End_ends_session_by_user()
    {
        var session = StartSession();

        Assert.True(_engine.End(session.Id));

        Assert.Empty(_engine.ActiveSessions);
        Assert.Equal(SessionEndReason.EndedByUser, Assert.Single(_ended).Reason);
        Assert.False(_engine.End(session.Id));
    }

    [Fact]
    public void Expiry_timer_from_old_session_does_not_end_a_new_session()
    {
        var first = StartSession(TimeSpan.FromMinutes(5));
        _engine.End(first.Id);
        _time.Advance(TimeSpan.FromMinutes(1));
        var second = StartSession(TimeSpan.FromMinutes(10));

        _time.Advance(TimeSpan.FromMinutes(4)); // momento em que a 1ª sessão expiraria

        Assert.Equal(second.Id, Assert.Single(_engine.ActiveSessions).Id);
    }

    [Fact]
    public void Starting_the_same_session_twice_is_rejected()
    {
        var session = StartSession();

        Assert.Throws<InvalidOperationException>(() => _engine.Start(session));
    }

    [Fact]
    public void Reconciliation_catches_process_missed_by_monitor()
    {
        StartSession();

        _processes.Add(500, SteamPath); // sem evento do monitor
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Empty(_processes.Terminated);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([500], _processes.Terminated);
    }

    [Fact]
    public void Falls_back_to_polling_when_monitor_is_unavailable()
    {
        _monitor.Unavailable = true;
        StartSession();

        Assert.True(_engine.IsUsingFallbackPolling);
        _processes.Add(600, SteamPath);
        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal([600], _processes.Terminated);
    }

    [Fact]
    public void Unexpected_monitor_error_still_starts_session_with_polling()
    {
        _monitor.StartException = new InvalidOperationException("parâmetro inválido");

        StartSession();
        _processes.Add(650, SteamPath);
        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.Single(_engine.ActiveSessions);
        Assert.True(_engine.IsUsingFallbackPolling);
        Assert.Equal([650], _processes.Terminated);
    }

    [Fact]
    public void Switches_to_polling_when_monitor_faults_mid_session()
    {
        StartSession();
        Assert.False(_engine.IsUsingFallbackPolling);

        _monitor.RaiseFault();
        _processes.Add(700, SteamPath);
        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.True(_engine.IsUsingFallbackPolling);
        Assert.Equal([700], _processes.Terminated);
    }

    [Fact]
    public void Access_denied_is_reported_once_and_not_retried_in_a_loop()
    {
        _processes.Add(800, SteamPath);
        _processes.AccessDenied.Add(800);

        StartSession();
        _time.Advance(TimeSpan.FromSeconds(30));
        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(1, _processes.TerminateAttempts);
        Assert.Equal(TerminationResult.AccessDenied, Assert.Single(_blocked).Result);
        Assert.True(_processes.IsRunning(800));
    }

    [Fact]
    public void Identity_mismatch_is_not_reported_as_blocked()
    {
        StartSession();

        // O evento diz steam.exe, mas o PID já pertence a outro executável quando vamos encerrar.
        _processes.Add(900, @"C:\Tools\editor.exe", name: "editor");
        _monitor.RaiseStarted(900, "steam.exe", SteamPath);

        Assert.Empty(_processes.Terminated);
        Assert.Empty(_blocked);
        Assert.True(_processes.IsRunning(900));
    }

    [Fact]
    public void Monitor_only_runs_during_a_session()
    {
        Assert.False(_monitor.IsRunning);
        var session = StartSession();
        Assert.True(_monitor.IsRunning);
        _engine.End(session.Id);
        Assert.False(_monitor.IsRunning);
    }

    [Fact]
    public void Starting_an_already_expired_session_is_rejected()
    {
        var session = FocusSession.StartTimer(TestData.Profile(paths: SteamPath), TimeSpan.FromMinutes(1), _time.GetUtcNow());
        _time.Advance(TimeSpan.FromMinutes(2));

        Assert.Throws<InvalidOperationException>(() => _engine.Start(session));
    }

    [Fact]
    public void Overlapping_sessions_block_the_union_of_their_rules()
    {
        StartSession(TimeSpan.FromMinutes(5), SteamPath);
        StartSession(TimeSpan.FromMinutes(10), TestData.DiscordPath);

        _processes.Add(1000, SteamPath);
        _processes.Add(1001, TestData.DiscordPath);
        _monitor.RaiseStarted(1000, "steam.exe", SteamPath);
        _monitor.RaiseStarted(1001, "discord.exe", TestData.DiscordPath);

        Assert.Equal([1000, 1001], _processes.Terminated);
        Assert.Equal(2, _engine.ActiveSessions.Count);
    }

    [Fact]
    public void Ending_one_session_keeps_rules_still_required_by_another()
    {
        var work = StartSession(TimeSpan.FromMinutes(30), SteamPath, TestData.DiscordPath);
        StartSession(TimeSpan.FromMinutes(30), SteamPath);

        Assert.True(_engine.End(work.Id));

        _processes.Add(1100, SteamPath);
        _processes.Add(1101, TestData.DiscordPath);
        _monitor.RaiseStarted(1100, "steam.exe", SteamPath);
        _monitor.RaiseStarted(1101, "discord.exe", TestData.DiscordPath);

        Assert.Equal([1100], _processes.Terminated);
        Assert.True(_processes.IsRunning(1101));
        Assert.True(_monitor.IsRunning);
    }

    [Fact]
    public void Each_session_expires_independently()
    {
        var shortSession = StartSession(TimeSpan.FromMinutes(5), TestData.DiscordPath);
        var longSession = StartSession(TimeSpan.FromMinutes(20), SteamPath);

        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(shortSession.Id, Assert.Single(_ended).Session.Id);
        Assert.Equal(longSession.Id, Assert.Single(_engine.ActiveSessions).Id);
        Assert.True(_monitor.IsRunning);

        _processes.Add(1200, TestData.DiscordPath);
        _processes.Add(1201, SteamPath);
        _time.Advance(TimeSpan.FromSeconds(30)); // reconciliação

        Assert.Equal([1201], _processes.Terminated);

        _time.Advance(TimeSpan.FromMinutes(15));
        Assert.Empty(_engine.ActiveSessions);
        Assert.False(_monitor.IsRunning);
    }

    [Fact]
    public void Monitor_is_started_once_for_overlapping_sessions()
    {
        StartSession(TimeSpan.FromMinutes(5), SteamPath);
        StartSession(TimeSpan.FromMinutes(5), TestData.DiscordPath);

        Assert.Equal(1, _monitor.StartCount);
    }

    [Fact]
    public void Dispose_does_not_report_sessions_as_ended()
    {
        StartSession();

        _engine.Dispose();

        Assert.Empty(_ended);
        Assert.False(_monitor.IsRunning);
    }
}
