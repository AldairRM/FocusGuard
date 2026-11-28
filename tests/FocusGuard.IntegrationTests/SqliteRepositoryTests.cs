using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;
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

    public SqliteRepositoryTests()
    {
        _database = new SqliteDatabase(_dir.File("focusguard.db"), NullLogger<SqliteDatabase>.Instance);
        _database.Initialize();
        _profiles = new SqliteProfileRepository(_database, TimeProvider.System);
        _sessions = new SqliteSessionRepository(_database, NullLogger<SqliteSessionRepository>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    private static ApplicationRule Rule(string path, string? shortcut = null) =>
        new(Guid.NewGuid(), ExecutablePath.Create(path), Path.GetFileNameWithoutExtension(path), shortcut);

    [Fact]
    public void New_database_gets_latest_schema_and_default_profiles()
    {
        Assert.Equal(1, _database.GetSchemaVersion());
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
