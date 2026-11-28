using System.Text;
using System.Text.Json;
using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Sessions;
using FocusGuard.Application.Web;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FocusGuard.UnitTests.Application;

/// <summary>Regras de sites no perfil, na sessão e no estado enviado à extensão.</summary>
public sealed class WebsiteRuleTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryProfileRepository _profiles = new();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly UnlockOptions _options = new() { PasswordHashIterations = TestData.FastIterations };
    private readonly BlockingEngine _engine;
    private readonly FocusService _focus;
    private readonly ProfileService _service;
    private readonly WebBridge _bridge;

    public WebsiteRuleTests()
    {
        _engine = new BlockingEngine(new FakeProcessMonitor(), new FakeProcessController(), _time, NullLogger<BlockingEngine>.Instance);
        _focus = new FocusService(_engine, _profiles, _sessions, _time, _options, NullLogger<FocusService>.Instance);
        _service = new ProfileService(
            _profiles, new RuleRegistrationService(new FakeExecutableResolver(), []), _engine, new FakeProcessController(), _options, NullLogger<ProfileService>.Instance);
        _bridge = new WebBridge(_focus, _time);
    }

    public void Dispose()
    {
        _bridge.Dispose();
        _focus.Dispose();
        _engine.Dispose();
    }

    private Profile AddProfile(UnlockLevel level = UnlockLevel.Normal, string name = "Trabalho")
    {
        var profile = new Profile(Guid.NewGuid(), name, UnlockPolicy.Create(level), []);
        _profiles.Add(profile);
        return profile;
    }

    private void AddSite(Profile profile, string pattern, bool isException = false, bool includeSubdomains = true)
    {
        var result = _service.AddWebsiteRule(profile.Id, pattern, includeSubdomains, isException);
        Assert.True(result.Succeeded, result.Error + " " + result.Detail);
    }

    [Fact]
    public void Add_normalizes_rejects_invalid_and_duplicates()
    {
        var profile = AddProfile();

        var added = _service.AddWebsiteRule(profile.Id, "https://www.YouTube.com/shorts/*", includeSubdomains: false, isException: false);
        Assert.True(added.Succeeded);
        Assert.Equal("youtube.com", added.Rule!.Host);
        Assert.Equal("/shorts", added.Rule.Path);
        Assert.False(added.Rule.IncludeSubdomains);

        Assert.Equal(WebsiteRuleError.AlreadyRegistered, _service.AddWebsiteRule(profile.Id, "youtube.com/shorts", false, false).Error);
        Assert.True(_service.AddWebsiteRule(profile.Id, "youtube.com/shorts", false, isException: true).Succeeded); // exceção é outro alvo

        var invalid = _service.AddWebsiteRule(profile.Id, "ftp://x.com", true, false);
        Assert.Equal(WebsiteRuleError.InvalidPattern, invalid.Error);
        Assert.NotNull(invalid.Detail);

        Assert.True(_service.AddWebsiteRule(profile.Id, "*.example.com", includeSubdomains: false, false).Rule!.IncludeSubdomains);
        Assert.Equal(WebsiteRuleError.ProfileNotFound, _service.AddWebsiteRule(Guid.NewGuid(), "x.com", true, false).Error);
        Assert.Equal(3, _service.Find(profile.Id)!.WebsiteRules.Count);
    }

    [Fact]
    public void Profile_with_only_sites_can_start_a_session_but_exceptions_alone_cannot()
    {
        var onlyException = AddProfile(name: "Exceções");
        AddSite(onlyException, "reddit.com/r/dotnet", isException: true);
        Assert.Equal(StartSessionError.NoRules, _focus.StartTimerSession(onlyException.Id, TimeSpan.FromMinutes(5)).Error);

        var sites = AddProfile();
        AddSite(sites, "youtube.com");
        var session = _focus.StartTimerSession(sites.Id, TimeSpan.FromMinutes(5)).Session!;

        Assert.True(session.Rules.IsEmpty);
        Assert.Equal("youtube.com", Assert.Single(session.WebsiteRules).Host);
    }

    [Fact]
    public void Session_keeps_a_snapshot_of_website_rules()
    {
        var profile = AddProfile();
        AddSite(profile, "youtube.com");
        var session = _focus.StartTimerSession(profile.Id, TimeSpan.FromMinutes(30)).Session!;

        AddSite(profile, "reddit.com");
        var rule = _service.Find(profile.Id)!.WebsiteRules.First(r => r.Host == "youtube.com");
        Assert.True(_service.RemoveWebsiteRule(profile.Id, rule.Id).Succeeded);

        Assert.Equal(["youtube.com"], _focus.FindSession(session.Id)!.WebsiteRules.Select(r => r.Host));
    }

    [Fact]
    public void Strict_session_blocks_weakening_site_changes()
    {
        var profile = AddProfile(UnlockLevel.Strict);
        AddSite(profile, "youtube.com");
        AddSite(profile, "youtube.com/feed/subscriptions", isException: true);
        Assert.True(_focus.StartTimerSession(profile.Id, TimeSpan.FromMinutes(30)).Succeeded);

        var rules = _service.Find(profile.Id)!.WebsiteRules;
        Assert.Equal(WebsiteRuleError.BlockedByStrictSession, _service.AddWebsiteRule(profile.Id, "youtube.com/music", true, isException: true).Error);
        Assert.Equal(WebsiteRuleError.BlockedByStrictSession, _service.RemoveWebsiteRule(profile.Id, rules.First(r => !r.IsException).Id).Error);

        // Reforçar é permitido: novo bloqueio e remoção de exceção.
        Assert.True(_service.AddWebsiteRule(profile.Id, "reddit.com", true, false).Succeeded);
        Assert.True(_service.RemoveWebsiteRule(profile.Id, rules.First(r => r.IsException).Id).Succeeded);

        _time.Advance(TimeSpan.FromMinutes(30));
        Assert.True(_service.RemoveWebsiteRule(profile.Id, rules.First(r => !r.IsException).Id).Succeeded);
    }

    [Fact]
    public void Bridge_state_lists_active_sessions_with_sites_only()
    {
        var sites = AddProfile();
        AddSite(sites, "youtube.com/shorts");
        AddSite(sites, "youtube.com/shorts/allowed", isException: true);
        var programsOnly = new Profile(Guid.NewGuid(), "Jogos", UnlockPolicy.Normal, [TestData.Rule(TestData.SteamPath)]);
        _profiles.Add(programsOnly);

        var session = _focus.StartTimerSession(sites.Id, TimeSpan.FromMinutes(10)).Session!;
        _focus.StartTimerSession(programsOnly.Id, TimeSpan.FromMinutes(10));

        var state = _bridge.CreateState();
        var dto = Assert.Single(state.Sessions);
        Assert.Equal(session.Id, dto.SessionId);
        Assert.Equal("Trabalho", dto.ProfileName);
        Assert.Equal(session.EndsAtUtc, dto.EndsAtUtc);
        Assert.Equal(2, dto.Rules.Count);
        Assert.Contains(dto.Rules, r => r.IsException && r.Path == "/shorts/allowed");

        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(_bridge.CreateState().Sessions);
    }

    [Fact]
    public void Bridge_raises_state_changed_when_sessions_start_and_end()
    {
        var profile = AddProfile();
        AddSite(profile, "youtube.com");
        var changes = 0;
        _bridge.StateChanged += (_, _) => changes++;

        _focus.StartTimerSession(profile.Id, TimeSpan.FromMinutes(1));
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(2, changes);
    }

    [Fact]
    public void Bridge_answers_only_valid_read_requests()
    {
        var hello = Parse(_bridge.Handle("""{"type":"hello","protocolVersion":1}"""u8));
        Assert.Equal("hello", hello.GetProperty("type").GetString());
        Assert.Equal(1, hello.GetProperty("protocolVersion").GetInt32());

        var state = Parse(_bridge.Handle("""{"type":"getState","protocolVersion":1}"""u8));
        Assert.Equal("state", state.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Array, state.GetProperty("sessions").ValueKind);

        Assert.Equal("unsupported-version", Parse(_bridge.Handle("""{"type":"hello","protocolVersion":2}"""u8)).GetProperty("code").GetString());
        Assert.Equal("unknown-type", Parse(_bridge.Handle("""{"type":"endSession","sessionId":"x"}"""u8)).GetProperty("code").GetString());
        Assert.Null(_bridge.Handle("não é json"u8));
        Assert.Null(_bridge.Handle("[1,2]"u8));
        Assert.Null(_bridge.Handle("""{"kind":"hello"}"""u8));
    }

    private static JsonElement Parse(byte[]? message)
    {
        Assert.NotNull(message);
        using var document = JsonDocument.Parse(message);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Framing_round_trips_and_rejects_invalid_lengths()
    {
        using var stream = new MemoryStream();
        var payload = Encoding.UTF8.GetBytes("""{"type":"hello"}""");
        await MessageFraming.WriteAsync(stream, payload, 1024);

        Assert.Equal(new byte[] { (byte)payload.Length, 0, 0, 0 }, stream.ToArray()[..4]); // little-endian

        stream.Position = 0;
        Assert.Equal(payload, await MessageFraming.ReadAsync(stream, 1024));
        Assert.Null(await MessageFraming.ReadAsync(stream, 1024)); // fim do fluxo

        await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReadAsync(new MemoryStream([0xFF, 0xFF, 0, 0]), 1024));
        await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReadAsync(new MemoryStream([0, 0, 0, 0]), 1024));
        await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReadAsync(new MemoryStream([10, 0, 0, 0, 1, 2]), 1024));
        await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReadAsync(new MemoryStream([10, 0]), 1024));
        await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.WriteAsync(new MemoryStream(), new byte[2048], 1024));
    }
}
