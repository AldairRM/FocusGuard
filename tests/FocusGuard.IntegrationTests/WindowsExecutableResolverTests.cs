using FocusGuard.Application.Rules;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

public sealed class WindowsExecutableResolverTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("focusguard-tests-").FullName;
    private readonly WindowsExecutableResolver _resolver = new(NullLogger<WindowsExecutableResolver>.Instance);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Resolves_shortcut_target_without_running_it()
    {
        var shortcut = Path.Combine(_directory, "Alvo.lnk");
        // Argumentos são ignorados: o atalho nunca é executado.
        ShellLinkInterop.CreateShortcut(shortcut, TestTarget.ExecutablePath, "--malicioso & calc.exe");

        var result = _resolver.ResolveShortcut(shortcut);

        Assert.Equal(ShortcutResolutionStatus.Resolved, result.Status);
        Assert.Equal(TestTarget.ExecutablePath, result.TargetPath, ignoreCase: true);
    }

    [Fact]
    public void Reports_corrupted_shortcut_as_invalid()
    {
        var shortcut = Path.Combine(_directory, "Quebrado.lnk");
        File.WriteAllText(shortcut, "isto não é um atalho");

        Assert.Equal(ShortcutResolutionStatus.Invalid, _resolver.ResolveShortcut(shortcut).Status);
    }

    [Fact]
    public void Registration_service_accepts_real_shortcut()
    {
        var shortcut = Path.Combine(_directory, "Meu Alvo.lnk");
        ShellLinkInterop.CreateShortcut(shortcut, TestTarget.ExecutablePath);
        var service = new RuleRegistrationService(_resolver, [Environment.GetFolderPath(Environment.SpecialFolder.Windows)]);

        var result = service.CreateRule(shortcut);

        Assert.True(result.Succeeded, result.Error.ToString());
        Assert.Equal(TestTarget.ExecutablePath, result.Rule!.ExecutablePath.Value, ignoreCase: true);
        Assert.Equal("Meu Alvo", result.Rule.DisplayName);
    }

    [Fact]
    public void Canonicalize_expands_short_names()
    {
        var longDir = Directory.CreateDirectory(Path.Combine(_directory, "Pasta Com Nome Longo")).FullName;
        var file = Path.Combine(longDir, "app.exe");
        File.WriteAllBytes(file, []);

        var canonical = _resolver.Canonicalize(file);

        Assert.Equal(file, canonical, ignoreCase: true);
    }
}
