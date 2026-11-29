using System.Text;
using System.Text.Json;
using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Control;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Sessions;
using FocusGuard.Application.Web;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static FocusGuard.UnitTests.TestData;

namespace FocusGuard.UnitTests.Application;

/// <summary>Contrato do painel: validação dos pedidos e regras de negócio aplicadas no motor.</summary>
public sealed class ControlDispatcherTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessMonitor _monitor = new();
    private readonly FakeProcessController _processes = new();
    private readonly FakeExecutableResolver _resolver = new();
    private readonly InMemoryProfileRepository _profiles = new();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly FakeExtensionConnections _extension = new();
    private readonly BlockingEngine _engine;
    private readonly FocusService _focus;
    private readonly ScheduleRunner _runner;
    private readonly ControlDispatcher _dispatcher;
    private readonly ControlConnectionState _connection = new();
    private int _nextId;

    public ControlDispatcherTests()
    {
        var options = new UnlockOptions { PasswordHashIterations = FastIterations };
        _engine = new BlockingEngine(_monitor, _processes, _time, NullLogger<BlockingEngine>.Instance);
        _focus = new FocusService(_engine, _profiles, _sessions, _time, options, NullLogger<FocusService>.Instance);
        var profiles = new ProfileService(
            _profiles, new RuleRegistrationService(_resolver, [@"C:\Windows"]), _engine, _processes, options, NullLogger<ProfileService>.Instance);
        var schedules = new ScheduleService(new InMemoryScheduleRepository(), _profiles, _engine, NullLogger<ScheduleService>.Instance);
        _runner = new ScheduleRunner(_focus, schedules, profiles, _time, new ScheduleRunnerOptions(), NullLogger<ScheduleRunner>.Instance);
        _dispatcher = new ControlDispatcher(_focus, profiles, schedules, _runner, _extension, _time, NullLogger<ControlDispatcher>.Instance);
    }

    public void Dispose()
    {
        _dispatcher.Dispose();
        _runner.Dispose();
        _focus.Dispose();
        _engine.Dispose();
    }

    private ControlResponse Send(string command, object? args = null, ControlConnectionState? connection = null)
    {
        var request = new ControlRequest(++_nextId, command, args is null ? null : ControlProtocol.ToElement(args));
        var bytes = _dispatcher.Handle(ControlProtocol.Serialize(request), connection ?? _connection);
        Assert.NotNull(bytes);
        var response = JsonSerializer.Deserialize<ControlResponse>(bytes, ControlProtocol.JsonOptions)!;
        Assert.Equal(request.Id, response.Id);
        return response;
    }

    private T Call<T>(string command, object? args = null)
    {
        var response = Send(command, args);
        Assert.True(response.Error is null, $"{response.Error}: {response.Message}");
        return response.Result!.Value.Deserialize<T>(ControlProtocol.JsonOptions)!;
    }

    private void Hello() => Call<HelloResult>(ControlCommands.Hello, new HelloArgs(ControlProtocol.Version));

    private Profile AddProfile(UnlockPolicy? policy = null, params string[] paths)
    {
        foreach (var path in paths)
        {
            _resolver.Files.Add(path);
        }

        var profile = Profile("Trabalho", policy, paths);
        _profiles.Add(profile);
        return profile;
    }

    [Fact]
    public void Commands_require_hello_with_the_same_version()
    {
        Assert.Equal(ControlErrors.HelloRequired, Send(ControlCommands.GetState).Error);
        Assert.Equal(ControlErrors.UnsupportedVersion, Send(ControlCommands.Hello, new HelloArgs(ControlProtocol.Version + 1)).Error);
        Assert.Equal(ControlErrors.UnsupportedVersion, Send(ControlCommands.Hello).Error);
        Assert.Equal(ControlErrors.HelloRequired, Send(ControlCommands.GetState).Error);

        var hello = Call<HelloResult>(ControlCommands.Hello, new HelloArgs(ControlProtocol.Version));
        Assert.Equal(ControlProtocol.Version, hello.ProtocolVersion);
        Assert.Null(Send(ControlCommands.GetState).Error);

        // O hello vale por conexão.
        Assert.Equal(ControlErrors.HelloRequired, Send(ControlCommands.GetState, connection: new ControlConnectionState()).Error);
    }

    [Theory]
    [InlineData("não é json")]
    [InlineData("[]")]
    [InlineData("{\"id\":1}")]
    [InlineData("{\"command\":\"getState\"}")]
    [InlineData("{\"id\":0,\"command\":\"getState\"}")]
    [InlineData("{\"id\":1,\"command\":\"getState\",\"type\":\"response\"}")]
    public void Malformed_envelopes_close_the_connection(string json) =>
        Assert.Null(_dispatcher.Handle(Encoding.UTF8.GetBytes(json), _connection));

    [Fact]
    public void Invalid_arguments_and_unknown_commands_are_rejected_without_side_effects()
    {
        Hello();
        var profile = AddProfile(paths: SteamPath);

        Assert.Equal(ControlErrors.UnknownCommand, Send("sessions.endAll").Error);
        Assert.Equal(ControlErrors.UnknownCommand, Send("system.exec", new { command = "cmd.exe" }).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.CreateProfile).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.CreateProfile, new { }).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.DeleteProfile, new ProfileIdArgs(Guid.Empty)).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.SetUnlockPolicy, new { profileId = profile.Id, level = "Lenient" }).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.SetUnlockPolicy, new { profileId = profile.Id, level = 0 }).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.StartTimerSession, new { profileId = "abc", duration = "00:05:00" }).Error);
        Assert.Equal(ControlErrors.InvalidArguments, Send(ControlCommands.AddSchedule, new { profileId = profile.Id, days = 1024, start = "09:00", end = "18:00" }).Error);

        Assert.Single(_profiles.GetAll());
        Assert.Equal(UnlockLevel.Normal, _profiles.Find(profile.Id)!.UnlockPolicy.Level);
        Assert.Empty(_engine.ActiveSessions);
    }

    [Fact]
    public void State_never_contains_the_password_hash()
    {
        Hello();
        var profile = AddProfile(Protected("segredo123"), SteamPath);

        var state = Call<EngineStateDto>(ControlCommands.GetState);
        var dto = Assert.Single(state.Profiles);
        Assert.Equal(profile.Id, dto.Id);
        Assert.Equal(UnlockLevel.Protected, dto.UnlockLevel);
        Assert.True(dto.HasPassword);

        var json = Encoding.UTF8.GetString(_dispatcher.SerializeState());
        foreach (var part in profile.UnlockPolicy.Password!.Encoded.Split('$').Where(p => p.Length >= 16))
        {
            Assert.DoesNotContain(part, json, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("segredo123", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Applications_from_the_panel_must_be_executables_and_are_revalidated()
    {
        Hello();
        var profile = AddProfile();
        _resolver.Files.Add(DiscordPath);
        _resolver.Files.Add(@"C:\Users\me\Desktop\Discord.lnk");

        // Atalhos são resolvidos no painel (contexto do usuário), nunca pelo serviço.
        var shortcut = Call<ApplicationCommandResult>(ControlCommands.AddApplication, new AddApplicationArgs(profile.Id, @"C:\Users\me\Desktop\Discord.lnk"));
        Assert.Equal(RuleRegistrationError.UnsupportedFileType, shortcut.Error);

        var missing = Call<ApplicationCommandResult>(ControlCommands.AddApplication, new AddApplicationArgs(profile.Id, @"C:\Apps\Missing\missing.exe"));
        Assert.Equal(RuleRegistrationError.FileNotFound, missing.Error);

        _resolver.Files.Add(@"C:\Windows\System32\notepad.exe");
        var system = Call<ApplicationCommandResult>(ControlCommands.AddApplication, new AddApplicationArgs(profile.Id, @"C:\Windows\System32\notepad.exe"));
        Assert.Equal(RuleRegistrationError.ProtectedExecutable, system.Error);

        var added = Call<ApplicationCommandResult>(
            ControlCommands.AddApplication,
            new AddApplicationArgs(profile.Id, DiscordPath, "Discord (atalho)", @"C:\Users\me\Desktop\Discord.lnk"));
        Assert.True(added.Succeeded);
        var rule = Assert.Single(_profiles.Find(profile.Id)!.ApplicationRules);
        Assert.Equal("Discord (atalho)", rule.DisplayName);
        Assert.Equal(@"C:\Users\me\Desktop\Discord.lnk", rule.SourceShortcutPath);

        // Metadados de exibição inválidos são descartados, não recusam o cadastro.
        _resolver.Files.Add(SteamPath);
        Call<ApplicationCommandResult>(ControlCommands.AddApplication, new AddApplicationArgs(profile.Id, SteamPath, "linha\nquebrada", "relativo.lnk"));
        var steam = _profiles.Find(profile.Id)!.ApplicationRules.Single(r => r.ExecutablePath.Value.EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("steam", steam.DisplayName);
        Assert.Null(steam.SourceShortcutPath);
    }

    [Fact]
    public void Strict_session_cannot_be_ended_or_weakened_through_the_pipe()
    {
        Hello();
        var profile = AddProfile(UnlockPolicy.Create(UnlockLevel.Strict), SteamPath);
        var started = Call<StartSessionCommandResult>(ControlCommands.StartTimerSession, new StartTimerArgs(profile.Id, TimeSpan.FromMinutes(30)));
        Assert.True(started.Succeeded);
        var sessionId = started.Session!.Id;

        var end = Call<EndSessionResult>(ControlCommands.EndSession, new EndSessionArgs(sessionId));
        Assert.Equal(EndSessionStatus.NotAllowed, end.Status);

        var level = Call<ProfileCommandResult>(ControlCommands.SetUnlockPolicy, new SetUnlockPolicyArgs(profile.Id, UnlockLevel.Normal));
        Assert.Equal(ProfileError.BlockedByStrictSession, level.Error);

        var ruleId = profile.ApplicationRules[0].Id;
        var remove = Call<ProfileCommandResult>(ControlCommands.RemoveApplication, new RemoveRuleArgs(profile.Id, ruleId));
        Assert.Equal(ProfileError.BlockedByStrictSession, remove.Error);

        var exception = Call<WebsiteCommandResult>(ControlCommands.AddWebsite, new AddWebsiteArgs(profile.Id, "youtube.com", true, IsException: true));
        Assert.Equal(WebsiteRuleError.BlockedByStrictSession, exception.Error);

        Assert.Single(_engine.ActiveSessions);
    }

    [Fact]
    public void Protected_session_ends_only_with_the_password()
    {
        Hello();
        var profile = AddProfile(Protected("segredo123"), SteamPath);
        var sessionId = Call<StartSessionCommandResult>(ControlCommands.StartTimerSession, new StartTimerArgs(profile.Id, TimeSpan.FromMinutes(30))).Session!.Id;

        Assert.Equal(EndSessionStatus.WrongResponse, Call<EndSessionResult>(ControlCommands.EndSession, new EndSessionArgs(sessionId, "errada")).Status);
        Assert.Equal(EndSessionStatus.Ended, Call<EndSessionResult>(ControlCommands.EndSession, new EndSessionArgs(sessionId, "segredo123")).Status);
        Assert.Empty(_engine.ActiveSessions);
    }

    [Fact]
    public void Hard_level_challenge_is_issued_by_the_engine()
    {
        Hello();
        var profile = AddProfile(UnlockPolicy.Create(UnlockLevel.Hard), SteamPath);
        var sessionId = Call<StartSessionCommandResult>(ControlCommands.StartTimerSession, new StartTimerArgs(profile.Id, TimeSpan.FromMinutes(30))).Session!.Id;

        Assert.Equal(EndSessionStatus.ChallengeRequired, Call<EndSessionResult>(ControlCommands.EndSession, new EndSessionArgs(sessionId, "qualquer")).Status);

        var challenge = Call<UnlockChallengeResult>(ControlCommands.RequestUnlock, new SessionIdArgs(sessionId)).Challenge!;
        Assert.Equal(UnlockPolicy.HardTextLength, challenge.TextToType!.Length);
        Assert.Equal(EndSessionStatus.Ended, Call<EndSessionResult>(ControlCommands.EndSession, new EndSessionArgs(sessionId, challenge.TextToType)).Status);

        Assert.Null(Call<UnlockChallengeResult>(ControlCommands.RequestUnlock, new SessionIdArgs(sessionId)).Challenge);
    }

    [Fact]
    public void Changes_and_engine_events_are_published()
    {
        Hello();
        var profile = AddProfile(paths: SteamPath);
        var stateChanges = 0;
        var events = new List<ControlEventMessage>();
        _dispatcher.StateChanged += (_, _) => stateChanges++;
        _dispatcher.EventRaised += (_, e) => events.Add(e);

        var created = Call<ProfileCommandResult>(ControlCommands.CreateProfile, new CreateProfileArgs("  Estudos  "));
        Assert.True(created.Succeeded);
        Assert.Equal("Estudos", created.Name);
        Assert.True(stateChanges > 0);

        _extension.Set(2);
        Assert.Equal(2, Call<EngineStateDto>(ControlCommands.GetState).ExtensionConnections);

        var session = Call<StartSessionCommandResult>(ControlCommands.StartTimerSession, new StartTimerArgs(profile.Id, TimeSpan.FromMinutes(5))).Session!;
        _processes.Add(4242, SteamPath);
        _monitor.RaiseStarted(4242, "steam", SteamPath);

        var blocked = Assert.Single(events, e => e.Event == ControlEvents.ProcessBlocked).Data.Deserialize<ProcessBlockedEventDto>(ControlProtocol.JsonOptions)!;
        Assert.Equal(TerminationResult.Terminated, blocked.Result);
        Assert.Equal(session.EndsAtUtc, blocked.ReleasedAtUtc);

        _time.Advance(TimeSpan.FromMinutes(5));
        var ended = Assert.Single(events, e => e.Event == ControlEvents.SessionEnded).Data.Deserialize<SessionEndedEventDto>(ControlProtocol.JsonOptions)!;
        Assert.Equal(SessionEndReason.Expired, ended.Reason);
        Assert.Equal(0, ended.RemainingSessions);
    }

    [Fact]
    public void Storage_notice_is_part_of_the_state()
    {
        Hello();
        _dispatcher.StorageNotice = "Dados recriados.";
        Assert.Equal("Dados recriados.", Call<EngineStateDto>(ControlCommands.GetState).StorageNotice);
    }

    private sealed class FakeExtensionConnections : IExtensionConnections
    {
        public int ConnectedClients { get; private set; }

        public event EventHandler? ConnectionsChanged;

        public void Set(int count)
        {
            ConnectedClients = count;
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
