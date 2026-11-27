using FocusGuard.Application.Rules;

namespace FocusGuard.UnitTests.Fakes;

internal sealed class FakeExecutableResolver : IExecutableResolver
{
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, ShortcutResolution> Shortcuts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ShortcutResolution ResolveShortcut(string shortcutPath) =>
        Shortcuts.GetValueOrDefault(shortcutPath, ShortcutResolution.Invalid);

    public bool FileExists(string path) => Files.Contains(path);

    public string Canonicalize(string path) => path;

    public string? GetDisplayName(string executablePath) => null;
}
