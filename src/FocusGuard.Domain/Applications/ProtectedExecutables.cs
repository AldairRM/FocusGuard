namespace FocusGuard.Domain.Applications;

/// <summary>
/// Executáveis que o FocusGuard nunca aceita como regra, para não derrubar o Windows,
/// ferramentas de recuperação ou o próprio ambiente de desenvolvimento.
/// </summary>
public static class ProtectedExecutables
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "csrss", "winlogon", "wininit", "services", "lsass", "lsaiso", "smss",
        "svchost", "dwm", "taskmgr", "sihost", "fontdrvhost", "ctfmon", "conhost", "dllhost",
        "runtimebroker", "searchhost", "searchapp", "shellexperiencehost", "startmenuexperiencehost",
        "textinputhost", "logonui", "userinit", "audiodg", "spoolsv", "msmpeng", "nissrv",
        "securityhealthservice", "securityhealthsystray", "mmc", "regedit", "cmd", "powershell",
        "pwsh", "windowsterminal", "openconsole", "narrator", "magnify", "osk", "dotnet",
        "focusguard", "focusguard.desktop", "focusguard.worker", "focusguard.nativehost",
    };

    /// <summary>
    /// Verdadeiro se o executável é essencial: nome protegido ou localizado em um dos diretórios
    /// protegidos (por exemplo, <c>C:\Windows</c> e a pasta do próprio FocusGuard).
    /// </summary>
    public static bool IsProtected(ExecutablePath path, IEnumerable<string> protectedDirectories)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(protectedDirectories);

        if (Names.Contains(path.FileNameWithoutExtension))
        {
            return true;
        }

        foreach (var directory in protectedDirectories)
        {
            var normalized = ExecutablePath.Normalize(directory);
            if (normalized is null)
            {
                continue;
            }

            var prefix = normalized + Path.DirectorySeparatorChar;
            if (path.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
