using System.IO;
using FocusGuard.Domain.Applications;

namespace FocusGuard.Desktop.ViewModels;

public sealed class RuleItem(ApplicationRule rule)
{
    public Guid Id => rule.Id;

    public string DisplayName => rule.DisplayName;

    public string ExecutablePath => rule.ExecutablePath.Value;

    public string Source => rule.SourceShortcutPath is null
        ? "Executável"
        : $"Atalho: {Path.GetFileName(rule.SourceShortcutPath)}";

    public string AccessibleName => $"{DisplayName}, {ExecutablePath}";
}
