using System.Diagnostics;
using System.Runtime.InteropServices;
using FocusGuard.Application.Rules;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Windows;

public sealed class WindowsExecutableResolver(ILogger<WindowsExecutableResolver> logger) : IExecutableResolver
{
    public ShortcutResolution ResolveShortcut(string shortcutPath)
    {
        try
        {
            var target = ShellLinkInterop.ReadTargetPath(shortcutPath);
            return target is null
                ? ShortcutResolution.NoFileTarget
                : new ShortcutResolution(ShortcutResolutionStatus.Resolved, target);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or FileNotFoundException or InvalidCastException)
        {
            logger.LogInformation(ex, "Atalho inválido ou ilegível.");
            return ShortcutResolution.Invalid;
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    public string Canonicalize(string path)
    {
        try
        {
            return NativeMethods.ToLongPath(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    public string? GetDisplayName(string executablePath)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(executablePath).FileDescription;
            return string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
