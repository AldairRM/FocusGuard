using FocusGuard.Application.Rules;
using FocusGuard.UnitTests.Fakes;

namespace FocusGuard.UnitTests.Application;

public class RuleRegistrationServiceTests
{
    private const string SteamExe = @"C:\Games\Steam\steam.exe";
    private const string SteamLnk = @"C:\Users\me\Desktop\Steam.lnk";

    private readonly FakeExecutableResolver _resolver = new();
    private readonly RuleRegistrationService _service;

    public RuleRegistrationServiceTests()
    {
        _service = new RuleRegistrationService(_resolver, [@"C:\Windows"]);
        _resolver.Files.Add(SteamExe);
    }

    [Fact]
    public void Registers_existing_exe()
    {
        var result = _service.CreateRule(SteamExe);

        Assert.True(result.Succeeded);
        Assert.Equal(SteamExe, result.Rule!.ExecutablePath.Value);
        Assert.Equal("steam", result.Rule.DisplayName);
        Assert.Null(result.Rule.SourceShortcutPath);
    }

    [Fact]
    public void Registers_shortcut_target_and_keeps_shortcut_name()
    {
        _resolver.Files.Add(SteamLnk);
        _resolver.Shortcuts[SteamLnk] = new ShortcutResolution(ShortcutResolutionStatus.Resolved, SteamExe);

        var result = _service.CreateRule(SteamLnk);

        Assert.True(result.Succeeded);
        Assert.Equal(SteamExe, result.Rule!.ExecutablePath.Value);
        Assert.Equal("Steam", result.Rule.DisplayName);
        Assert.Equal(SteamLnk, result.Rule.SourceShortcutPath);
    }

    [Theory]
    [InlineData(ShortcutResolutionStatus.Invalid, RuleRegistrationError.InvalidShortcut)]
    [InlineData(ShortcutResolutionStatus.NoFileTarget, RuleRegistrationError.ShortcutWithoutExecutable)]
    public void Rejects_unresolvable_shortcuts(ShortcutResolutionStatus status, RuleRegistrationError expected)
    {
        _resolver.Files.Add(SteamLnk);
        _resolver.Shortcuts[SteamLnk] = new ShortcutResolution(status);

        Assert.Equal(expected, _service.CreateRule(SteamLnk).Error);
    }

    [Fact]
    public void Rejects_shortcut_pointing_to_non_executable()
    {
        const string document = @"C:\Docs\report.pdf";
        _resolver.Files.Add(SteamLnk);
        _resolver.Files.Add(document);
        _resolver.Shortcuts[SteamLnk] = new ShortcutResolution(ShortcutResolutionStatus.Resolved, document);

        Assert.Equal(RuleRegistrationError.ShortcutWithoutExecutable, _service.CreateRule(SteamLnk).Error);
    }

    [Fact]
    public void Rejects_shortcut_whose_target_no_longer_exists()
    {
        _resolver.Files.Add(SteamLnk);
        _resolver.Shortcuts[SteamLnk] = new ShortcutResolution(ShortcutResolutionStatus.Resolved, @"C:\Removed\game.exe");

        Assert.Equal(RuleRegistrationError.FileNotFound, _service.CreateRule(SteamLnk).Error);
    }

    [Theory]
    [InlineData(@"C:\Games\missing.exe", RuleRegistrationError.FileNotFound)]
    [InlineData(@"C:\Games\notes.txt", RuleRegistrationError.UnsupportedFileType)]
    [InlineData(@"C:\Games\game.url", RuleRegistrationError.UnsupportedFileType)]
    [InlineData("", RuleRegistrationError.InvalidPath)]
    public void Rejects_invalid_input(string path, RuleRegistrationError expected)
    {
        Assert.Equal(expected, _service.CreateRule(path).Error);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\taskmgr.exe")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"D:\Portable\cmd.exe")]
    public void Rejects_protected_executables(string path)
    {
        _resolver.Files.Add(path);

        Assert.Equal(RuleRegistrationError.ProtectedExecutable, _service.CreateRule(path).Error);
    }
}
