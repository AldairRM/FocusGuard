using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;
using FocusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

/// <summary>SQLite real em arquivo temporário.</summary>
public sealed class SqliteRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _dir = new();
    private readonly SqliteDatabase _database;
    private readonly SqliteProfileRepository _profiles;
    private readonly SqliteSessionRepository _sessions;
    private readonly SqliteScheduleRepository _schedules;

    public SqliteRepositoryTests()
    {
        _database = new SqliteDatabase(_dir.File("focusguard.db"), NullLogger<SqliteDatabase>.Instance);
        _database.Initialize();
        _profiles = new SqliteProfileRepository(_database, TimeProvider.System);
        _sessions = new SqliteSessionRepository(_database, NullLogger<SqliteSessionRepository>.Instance);
        _schedules = new SqliteScheduleRepository(_database, TimeProvider.System, NullLogger<SqliteScheduleRepository>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    private static ApplicationRule Rule(string path, string? shortcut = null) =>
        new(Guid.NewGuid(), ExecutablePath.Create(path), Path.GetFileNameWithoutExtension(path), shortcut);

    [Fact]
    public void New_database_gets_latest_schema_and_default_profiles()
    {
        Assert.Equal(SqliteMigrations.LatestVersion, _database.GetSchemaVersion());
        Assert.Equal(["Trabalho", "Estudos", "Hora de dormir"], _profiles.GetAll().Select(p => p.Name));
        Assert.All(_profiles.GetAll(), p => Assert.Equal(UnlockLevel.Normal, p.UnlockPolicy.Level));
    }

    [Fact]
    public void Initialize_is_idempotent_and_keeps_data()
    {
        var profile = new Profile(Guid.NewGuid(), "Leitura", UnlockPolicy.Normal, [Rule(@"C:\Games\game.exe")]);
        _profiles.Add(profile);

        _database.Initialize();

        Assert.Equal(4, _profiles.GetAll().Count);
        Assert.Single(_profiles.Find(profile.Id)!.ApplicationRules);
    }

    [Fact]
    public void Profiles_and_rules_round_trip()
    {
        var hash = PasswordHash.Create("segredo123", 1_000);
        var rule = Rule(@"C:\Games\Steam\steam.exe", @"C:\Users\Public\Desktop\Steam.lnk");
        var profile = new Profile(Guid.NewGuid(), "Jogos", UnlockPolicy.Create(UnlockLevel.Protected, hash), [rule]);

        _profiles.Add(profile);
        var loaded = _profiles.Find(profile.Id)!;

        Assert.Equal("Jogos", loaded.Name);
        Assert.Equal(UnlockLevel.Protected, loaded.UnlockPolicy.Level);
        Assert.True(loaded.UnlockPolicy.Password!.Verify("segredo123"));
        var loadedRule = Assert.Single(loaded.ApplicationRules);
        Assert.Equal(rule.Id, loadedRule.Id);
        Assert.Equal(rule.ExecutablePath, loadedRule.ExecutablePath);
        Assert.Equal(rule.SourceShortcutPath, loadedRule.SourceShortcutPath);
    }

    [Fact]
    public void Update_add_and_remove_rules_and_delete_profile()
    {
        var profile = _profiles.GetAll()[0];
        var rule = Rule(@"C:\Games\game.exe");

        _profiles.AddApplicationRule(profile.Id, rule);
        _profiles.Update(profile.WithName("Trabalho remoto").WithUnlockPolicy(UnlockPolicy.Create(UnlockLevel.Hard)));

        var updated = _profiles.Find(profile.Id)!;
        Assert.Equal("Trabalho remoto", updated.Name);
        Assert.Equal(UnlockLevel.Hard, updated.UnlockPolicy.Level);
        Assert.Single(updated.ApplicationRules);

        Assert.True(_profiles.RemoveApplicationRule(profile.Id, rule.Id));
        Assert.Empty(_profiles.Find(profile.Id)!.ApplicationRules);

        Assert.True(_profiles.Delete(profile.Id));
        Assert.Null(_profiles.Find(profile.Id));
    }

    [Fact]
    public void Same_path_twice_in_a_profile_violates_constraint()
    {
        var profile = _profiles.GetAll()[0];
        _profiles.AddApplicationRule(profile.Id, Rule(@"C:\Games\game.exe"));

        Assert.Throws<StorageException>(() => _profiles.AddApplicationRule(profile.Id, Rule(@"c:\games\GAME.EXE")));

        // Outro perfil pode ter o mesmo programa.
        _profiles.AddApplicationRule(_profiles.GetAll()[1].Id, Rule(@"C:\Games\game.exe"));
    }

    [Fact]
    public void Sessions_persist_snapshot_and_finish()
    {
        var profile = new Profile(Guid.NewGuid(), "Foco", UnlockPolicy.Create(UnlockLevel.Strict), [Rule(@"C:\Games\game.exe")]);
        _profiles.Add(profile);
        var session = FocusSession.StartTimer(profile, TimeSpan.FromMinutes(25), Now);

        _sessions.Add(session);
        _profiles.Delete(profile.Id); // histórico sobrevive à exclusão do perfil

        var loaded = Assert.Single(_sessions.GetUnfinished());
        Assert.Equal(session.Id, loaded.Id);
        Assert.Equal("Foco", loaded.ProfileName);
        Assert.Equal(session.StartedAtUtc, loaded.StartedAtUtc);
        Assert.Equal(session.EndsAtUtc, loaded.EndsAtUtc);
        Assert.Equal(UnlockLevel.Strict, loaded.UnlockPolicy.Level);
        Assert.NotNull(loaded.Rules.Match(@"C:\Games\game.exe"));

        _sessions.MarkEnded(session.Id, SessionEndReason.Expired, Now.AddMinutes(25));
        Assert.Empty(_sessions.GetUnfinished());
    }

    [Fact]
    public void Protected_session_with_unreadable_hash_is_restored_as_strict()
    {
        var hash = PasswordHash.Create("segredo123", 1_000);
        var profile = new Profile(Guid.NewGuid(), "Foco", UnlockPolicy.Create(UnlockLevel.Protected, hash), [Rule(@"C:\Games\game.exe")]);
        _profiles.Add(profile);
        var session = FocusSession.StartTimer(profile, TimeSpan.FromMinutes(25), Now);
        _sessions.Add(session);

        using (var connection = new SqliteConnection($"Data Source={_database.DatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE focus_sessions SET password_hash = 'corrompido';";
            command.ExecuteNonQuery();
        }

        Assert.Equal(UnlockLevel.Strict, Assert.Single(_sessions.GetUnfinished()).UnlockPolicy.Level);
    }

    [Fact]
    public void Session_survives_reopening_the_database_like_a_reboot()
    {
        var profiles = _profiles.GetAll();
        _profiles.AddApplicationRule(profiles[0].Id, Rule(@"C:\Games\game.exe"));
        var session = FocusSession.StartTimer(_profiles.Find(profiles[0].Id)!, TimeSpan.FromMinutes(25), Now);
        _sessions.Add(session);

        SqliteConnection.ClearAllPools();
        var reopened = new SqliteDatabase(_database.DatabasePath, NullLogger<SqliteDatabase>.Instance);
        reopened.Initialize();

        var loaded = Assert.Single(new SqliteSessionRepository(reopened, NullLogger<SqliteSessionRepository>.Instance).GetUnfinished());
        Assert.Equal(session.EndsAtUtc, loaded.EndsAtUtc);
    }

    [Fact]
    public void Schedules_round_trip_and_are_deleted_with_their_profile()
    {
        var profile = _profiles.GetAll()[0];
        var overnight = new Schedule(Guid.NewGuid(), profile.Id, WeekDays.Friday | WeekDays.Saturday, new TimeOnly(22, 30), new TimeOnly(6, 0));
        var work = new Schedule(Guid.NewGuid(), profile.Id, WeekDays.Thursday, new TimeOnly(9, 0), new TimeOnly(18, 0), isEnabled: false);

        _schedules.Add(overnight);
        _schedules.Add(work);

        var loaded = _schedules.Find(overnight.Id)!;
        Assert.Equal(WeekDays.Friday | WeekDays.Saturday, loaded.Days);
        Assert.Equal(new TimeOnly(22, 30), loaded.Start);
        Assert.Equal(new TimeOnly(6, 0), loaded.End);
        Assert.True(loaded.IsEnabled);
        Assert.Equal([overnight.Id, work.Id], _schedules.GetAll().Select(s => s.Id));

        _schedules.Update(work.With(WeekDays.Weekdays, new TimeOnly(8, 0), new TimeOnly(12, 0), isEnabled: true));
        var updated = _schedules.Find(work.Id)!;
        Assert.Equal(WeekDays.Weekdays, updated.Days);
        Assert.True(updated.IsEnabled);

        Assert.True(_schedules.Delete(work.Id));
        Assert.True(_profiles.Delete(profile.Id));
        Assert.Empty(_schedules.GetAll());
    }

    [Fact]
    public void Scheduled_session_keeps_its_occurrence_after_reopening()
    {
        var profile = _profiles.GetAll()[0];
        _profiles.AddApplicationRule(profile.Id, Rule(@"C:\Games\game.exe"));
        var schedule = new Schedule(Guid.NewGuid(), profile.Id, WeekDays.All, new TimeOnly(9, 0), new TimeOnly(18, 0));
        _schedules.Add(schedule);
        var occurrence = new ScheduleOccurrence(Now.AddHours(-3), Now.AddHours(6));
        var session = FocusSession.StartScheduled(_profiles.Find(profile.Id)!, schedule.Id, occurrence, Now);

        Assert.False(_sessions.HasSessionForOccurrence(schedule.Id, occurrence.StartUtc));
        _sessions.Add(session);
        _sessions.MarkEnded(session.Id, SessionEndReason.EndedByUser, Now.AddMinutes(5));

        // Encerrada antes do fim: a ocorrência continua registrada; outra ocorrência não.
        Assert.True(_sessions.HasSessionForOccurrence(schedule.Id, occurrence.StartUtc));
        Assert.False(_sessions.HasSessionForOccurrence(schedule.Id, occurrence.StartUtc.AddDays(1)));

        var next = FocusSession.StartScheduled(_profiles.Find(profile.Id)!, schedule.Id, occurrence with { StartUtc = Now.AddHours(-1) }, Now);
        _sessions.Add(next);
        var loaded = Assert.Single(_sessions.GetUnfinished());
        Assert.Equal(new ScheduleOrigin(schedule.Id, Now.AddHours(-1)), loaded.Schedule);
        Assert.Equal(occurrence.EndUtc, loaded.EndsAtUtc);
    }

    [Fact]
    public void Website_rules_round_trip_in_profiles_and_session_snapshots()
    {
        var profile = _profiles.GetAll()[0];
        var block = new WebsiteRule(Guid.NewGuid(), "reddit.com", true, "", false);
        var exception = new WebsiteRule(Guid.NewGuid(), "reddit.com", true, "/r/dotnet", true);
        _profiles.AddWebsiteRule(profile.Id, block);
        _profiles.AddWebsiteRule(profile.Id, exception);

        var loaded = _profiles.Find(profile.Id)!;
        Assert.Equal([block, exception], loaded.WebsiteRules);
        Assert.Throws<StorageException>(() => _profiles.AddWebsiteRule(profile.Id, block with { }));

        var session = FocusSession.StartTimer(loaded, TimeSpan.FromMinutes(25), Now);
        _sessions.Add(session);
        Assert.True(_profiles.RemoveWebsiteRule(profile.Id, block.Id));

        var restored = Assert.Single(_sessions.GetUnfinished());
        Assert.True(restored.Rules.IsEmpty);
        Assert.Equal([block, exception], restored.WebsiteRules);

        Assert.True(_profiles.Delete(profile.Id));
        using var connection = new SqliteConnection($"Data Source={_database.DatabasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM website_rules;";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public void Version_1_database_is_upgraded_keeping_data()
    {
        var path = _dir.File("v1.db");
        var sessionId = Guid.NewGuid();
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = SqliteMigrations.All[0].Sql + $"""

                PRAGMA user_version = 1;
                INSERT INTO application_rules (id, profile_id, executable_path, display_name, created_at_utc)
                VALUES ('{Guid.NewGuid()}', '6f1c2a4e-0b8d-4c55-9a51-3d2e7f9b1a01', 'C:\Games\game.exe', 'game', 0);
                INSERT INTO focus_sessions (id, profile_id, profile_name, kind, started_at_utc, ends_at_utc, unlock_level)
                VALUES ('{sessionId}', '6f1c2a4e-0b8d-4c55-9a51-3d2e7f9b1a01', 'Trabalho', 0, {Now.ToUnixTimeMilliseconds()}, {Now.AddMinutes(25).ToUnixTimeMilliseconds()}, 2);
                INSERT INTO session_application_rules (session_id, rule_id, executable_path, display_name)
                VALUES ('{sessionId}', '{Guid.NewGuid()}', 'C:\Games\game.exe', 'game');
                """;
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var database = new SqliteDatabase(path, NullLogger<SqliteDatabase>.Instance);
        database.Initialize();

        Assert.Equal(SqliteMigrations.LatestVersion, database.GetSchemaVersion());
        Assert.Single(new SqliteProfileRepository(database, TimeProvider.System).GetAll()[0].ApplicationRules);
        var session = Assert.Single(new SqliteSessionRepository(database, NullLogger<SqliteSessionRepository>.Instance).GetUnfinished());
        Assert.Equal(sessionId, session.Id);
        Assert.Null(session.Schedule);
        Assert.Empty(new SqliteScheduleRepository(database, TimeProvider.System, NullLogger<SqliteScheduleRepository>.Instance).GetAll());
    }

    [Fact]
    public void Database_from_newer_version_is_refused()
    {
        using (var connection = new SqliteConnection($"Data Source={_database.DatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99;";
            command.ExecuteNonQuery();
        }

        var ex = Assert.Throws<StorageException>(_database.Initialize);
        Assert.Contains("versão mais nova", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupted_file_is_reported_and_can_be_moved_to_backup()
    {
        var path = _dir.File("corrompido.db");
        File.WriteAllText(path, "isto não é um banco SQLite, apenas texto qualquer para simular corrupção.");
        var database = new SqliteDatabase(path, NullLogger<SqliteDatabase>.Instance);

        Assert.Throws<StorageException>(database.Initialize);

        var backup = database.MoveToBackup(Now);
        Assert.True(File.Exists(backup));
        Assert.False(File.Exists(path));

        database.Initialize();
        Assert.Equal(3, new SqliteProfileRepository(database, TimeProvider.System).GetAll().Count);
    }

    [Fact]
    public void Focus_service_restores_session_from_sqlite_after_restart()
    {
        var profile = _profiles.GetAll()[0];
        _profiles.AddApplicationRule(profile.Id, Rule(TestTarget.ExecutablePath));
        var options = new UnlockOptions();

        Guid sessionId;
        using (var engine = NewEngine())
        using (var focus = new FocusService(engine, _profiles, _sessions, TimeProvider.System, options, NullLogger<FocusService>.Instance))
        {
            sessionId = focus.StartTimerSession(profile.Id, TimeSpan.FromMinutes(10)).Session!.Id;
        }

        // "Reinício": novos objetos, mesmo arquivo.
        using (var engine = NewEngine())
        using (var focus = new FocusService(engine, _profiles, _sessions, TimeProvider.System, options, NullLogger<FocusService>.Instance))
        {
            var restored = Assert.Single(focus.RestoreSessions());
            Assert.Equal(sessionId, restored.Id);
            Assert.True(focus.TryEndSession(sessionId).Succeeded);
        }

        Assert.Empty(_sessions.GetUnfinished());
    }

    private static BlockingEngine NewEngine() =>
        new(new NoOpMonitor(), new NoOpController(), TimeProvider.System, NullLogger<BlockingEngine>.Instance);

    private sealed class NoOpMonitor : FocusGuard.Application.Processes.IProcessMonitor
    {
        public event EventHandler<FocusGuard.Application.Processes.ProcessStartedEventArgs>? ProcessStarted { add { } remove { } }

        public event EventHandler<FocusGuard.Application.Processes.ProcessMonitorFaultedEventArgs>? Faulted { add { } remove { } }

        public bool IsRunning => false;

        public void Start()
        {
        }

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class NoOpController : FocusGuard.Application.Processes.IProcessController
    {
        public IReadOnlyList<FocusGuard.Application.Processes.RunningProcess> GetRunningProcesses() => [];

        public string? TryGetExecutablePath(int processId) => null;

        public FocusGuard.Application.Processes.TerminationResult TryTerminate(int processId, string expectedExecutablePath) =>
            FocusGuard.Application.Processes.TerminationResult.NotFound;

        public IReadOnlyList<FocusGuard.Application.Processes.RunningApplication> GetRunningApplications() => [];
    }
}
