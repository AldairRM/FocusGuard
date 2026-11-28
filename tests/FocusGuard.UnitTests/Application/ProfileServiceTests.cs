using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FocusGuard.UnitTests.Application;

public sealed class ProfileServiceTests : IDisposable
{
    private const string ProtectedDir = @"C:\Windows";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessMonitor _monitor = new();
    private readonly FakeProcessController _processes = new();
    private readonly FakeExecutableResolver _resolver = new();
    private readonly InMemoryProfileRepository _profiles = new();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly BlockingEngine _engine;
    private readonly FocusService _focus;
    private readonly ProfileService _service;

    public ProfileServiceTests()
    {
        _resolver.Files.UnionWith([TestData.SteamPath, TestData.DiscordPath]);
        var options = new UnlockOptions { PasswordHashIterations = TestData.FastIterations };
        _engine = new BlockingEngine(_monitor, _processes, _time, NullLogger<BlockingEngine>.Instance);
        _focus = new FocusService(_engine, _profiles, _sessions, _time, options, NullLogger<FocusService>.Instance);
        _service = new ProfileService(
            _profiles,
            new RuleRegistrationService(_resolver, [ProtectedDir]),
            _engine,
            _processes,
            options,
            NullLogger<ProfileService>.Instance);
    }

    public void Dispose()
    {
        _focus.Dispose();
        _engine.Dispose();
    }

    private Profile CreateProfile(string name = "Trabalho", params string[] programs)
    {
        var profile = _service.Create(name).Profile!;
        foreach (var program in programs)
        {
            Assert.True(_service.AddApplicationRule(profile.Id, program).Succeeded);
        }

        return _service.Find(profile.Id)!;
    }

    private FocusSession StartSession(Guid profileId, UnlockLevel level, string? password = null)
    {
        Assert.True(_service.SetUnlockPolicy(profileId, level, password).Succeeded);
        return _focus.StartTimerSession(profileId, TimeSpan.FromMinutes(30)).Session!;
    }

    [Fact]
    public void Profiles_are_created_renamed_and_deleted()
    {
        var work = CreateProfile("Trabalho");
        var study = CreateProfile("Estudos");

        Assert.True(_service.Rename(study.Id, "Estudos de .NET").Succeeded);
        Assert.Equal("Estudos de .NET", _service.Find(study.Id)!.Name);

        Assert.True(_service.Delete(study.Id).Succeeded);
        Assert.Equal(work.Id, Assert.Single(_service.GetProfiles()).Id);
    }

    [Fact]
    public void Names_must_be_valid_and_unique_ignoring_case()
    {
        var work = CreateProfile("Trabalho");
        var study = CreateProfile("Estudos");

        Assert.Equal(ProfileError.DuplicateName, _service.Create("trabalho").Error);
        Assert.Equal(ProfileError.DuplicateName, _service.Rename(study.Id, " TRABALHO ").Error);
        Assert.Equal(ProfileError.InvalidName, _service.Create("   ").Error);
        Assert.True(_service.Rename(work.Id, "trabalho").Succeeded); // mudar só a caixa do próprio nome
    }

    [Fact]
    public void Last_profile_cannot_be_deleted()
    {
        var only = CreateProfile();

        Assert.Equal(ProfileError.LastProfile, _service.Delete(only.Id).Error);
    }

    [Fact]
    public void Profiles_have_independent_rules()
    {
        var work = CreateProfile("Trabalho", TestData.SteamPath);
        var study = CreateProfile("Estudos", TestData.SteamPath, TestData.DiscordPath);

        Assert.True(_service.RemoveApplicationRule(study.Id, study.ApplicationRules[0].Id).Succeeded);

        Assert.Single(_service.Find(work.Id)!.ApplicationRules);
        Assert.Single(_service.Find(study.Id)!.ApplicationRules);
    }

    [Fact]
    public void Duplicate_rule_in_same_profile_is_reported()
    {
        var work = CreateProfile("Trabalho", TestData.SteamPath);

        var again = _service.AddApplicationRule(work.Id, @"c:\games\steam\STEAM.EXE");

        Assert.Equal(RuleRegistrationError.AlreadyRegistered, again.Error);
        Assert.Single(_service.Find(work.Id)!.ApplicationRules);
        Assert.Equal(RuleRegistrationError.ProfileNotFound, _service.AddApplicationRule(Guid.NewGuid(), TestData.SteamPath).Error);
    }

    [Fact]
    public void Strict_session_blocks_weakening_edits_until_it_ends()
    {
        var work = CreateProfile("Trabalho", TestData.SteamPath, TestData.DiscordPath);
        CreateProfile("Estudos");
        var session = StartSession(work.Id, UnlockLevel.Strict);

        Assert.True(_service.IsLockedByStrictSession(work.Id));
        Assert.Equal(ProfileError.BlockedByStrictSession, _service.RemoveApplicationRule(work.Id, work.ApplicationRules[0].Id).Error);
        Assert.Equal(ProfileError.BlockedByStrictSession, _service.SetUnlockPolicy(work.Id, UnlockLevel.Normal).Error);
        Assert.Equal(ProfileError.BlockedByStrictSession, _service.SetUnlockPolicy(work.Id, UnlockLevel.Protected, "segredo123").Error);
        Assert.Equal(ProfileError.HasActiveSession, _service.Delete(work.Id).Error);
        Assert.Equal(2, _service.Find(work.Id)!.ApplicationRules.Count);
        Assert.Equal(UnlockLevel.Strict, _service.Find(work.Id)!.UnlockPolicy.Level);

        // Reforçar e renomear continuam permitidos.
        Assert.True(_service.Rename(work.Id, "Trabalho focado").Succeeded);

        _time.Advance(session.Duration);

        Assert.False(_service.IsLockedByStrictSession(work.Id));
        Assert.True(_service.RemoveApplicationRule(work.Id, work.ApplicationRules[0].Id).Succeeded);
        Assert.True(_service.SetUnlockPolicy(work.Id, UnlockLevel.Normal).Succeeded);
    }

    [Fact]
    public void Editing_profile_during_non_strict_session_does_not_weaken_the_session()
    {
        var work = CreateProfile("Trabalho", TestData.SteamPath);
        StartSession(work.Id, UnlockLevel.Hard);

        Assert.True(_service.RemoveApplicationRule(work.Id, work.ApplicationRules[0].Id).Succeeded);
        Assert.True(_service.SetUnlockPolicy(work.Id, UnlockLevel.Normal).Succeeded);

        // A sessão continua com o snapshot: programa bloqueado e nível Difícil.
        _processes.Add(30, TestData.SteamPath);
        _monitor.RaiseStarted(30, "steam.exe", TestData.SteamPath);
        Assert.Equal([30], _processes.Terminated);
        var session = Assert.Single(_focus.ActiveSessions);
        Assert.Equal(EndSessionStatus.ChallengeRequired, _focus.TryEndSession(session.Id).Status);
    }

    [Fact]
    public void Rule_added_during_session_applies_only_to_next_session()
    {
        var work = CreateProfile("Trabalho", TestData.SteamPath);
        var session = StartSession(work.Id, UnlockLevel.Normal);

        Assert.True(_service.AddApplicationRule(work.Id, TestData.DiscordPath).Succeeded);
        _processes.Add(40, TestData.DiscordPath);
        _monitor.RaiseStarted(40, "discord.exe", TestData.DiscordPath);
        Assert.True(_processes.IsRunning(40));

        _focus.TryEndSession(session.Id);
        _focus.StartTimerSession(work.Id, TimeSpan.FromMinutes(5));
        Assert.Equal([40], _processes.Terminated);
    }

    [Fact]
    public void Protected_level_requires_a_valid_password_and_can_keep_the_current_one()
    {
        var work = CreateProfile();

        Assert.Equal(ProfileError.PasswordRequired, _service.SetUnlockPolicy(work.Id, UnlockLevel.Protected).Error);
        Assert.Equal(ProfileError.PasswordTooShort, _service.SetUnlockPolicy(work.Id, UnlockLevel.Protected, "123").Error);

        Assert.True(_service.SetUnlockPolicy(work.Id, UnlockLevel.Protected, "segredo123").Succeeded);
        var hash = _service.Find(work.Id)!.UnlockPolicy.Password!.Encoded;

        Assert.True(_service.SetUnlockPolicy(work.Id, UnlockLevel.Protected).Succeeded);
        Assert.Equal(hash, _service.Find(work.Id)!.UnlockPolicy.Password!.Encoded);

        Assert.True(_service.SetUnlockPolicy(work.Id, UnlockLevel.Moderate).Succeeded);
        Assert.Null(_service.Find(work.Id)!.UnlockPolicy.Password);
    }

    [Fact]
    public void Running_applications_exclude_protected_duplicates_and_mark_registered()
    {
        var work = CreateProfile("Trabalho", TestData.SteamPath);
        _processes.Add(50, TestData.SteamPath);
        _processes.Add(51, TestData.DiscordPath);
        _processes.Add(52, TestData.DiscordPath);
        _processes.Add(53, @"C:\Windows\System32\notepad.exe");
        _processes.Add(54, @"C:\Tools\explorer.exe");
        _processes.Add(55, path: null, name: "elevated");
        _processes.WithVisibleWindow.Add(52);

        var candidates = _service.GetRunningApplications(work.Id);

        Assert.Equal(2, candidates.Count);
        var discord = candidates[0];
        Assert.Equal(TestData.DiscordPath, discord.ExecutablePath.Value);
        Assert.True(discord.HasVisibleWindow);
        Assert.False(discord.AlreadyInProfile);
        Assert.True(candidates[1].AlreadyInProfile);
    }
}
