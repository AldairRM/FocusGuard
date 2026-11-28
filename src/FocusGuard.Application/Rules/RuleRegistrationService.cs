using FocusGuard.Domain.Applications;

namespace FocusGuard.Application.Rules;

public enum RuleRegistrationError
{
    None,
    UnsupportedFileType,
    FileNotFound,
    InvalidShortcut,
    ShortcutWithoutExecutable,
    InvalidPath,
    ProtectedExecutable,
    AlreadyRegistered,
    ProfileNotFound,
}

public sealed record RuleRegistrationResult(RuleRegistrationError Error, ApplicationRule? Rule = null, string? Detail = null)
{
    public bool Succeeded => Error == RuleRegistrationError.None;

    public static RuleRegistrationResult Success(ApplicationRule rule) => new(RuleRegistrationError.None, rule);

    public static RuleRegistrationResult Failure(RuleRegistrationError error, string? detail = null) => new(error, null, detail);
}

/// <summary>Transforma um arquivo <c>.exe</c> ou <c>.lnk</c> em <see cref="ApplicationRule"/> validada.</summary>
public sealed class RuleRegistrationService(IExecutableResolver resolver, IEnumerable<string> protectedDirectories)
{
    private readonly string[] _protectedDirectories = [.. protectedDirectories];

    public bool IsProtected(ExecutablePath path) => ProtectedExecutables.IsProtected(path, _protectedDirectories);

    public string? GetDisplayName(ExecutablePath path) => resolver.GetDisplayName(path.Value);

    public RuleRegistrationResult CreateRule(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.InvalidPath);
        }

        var extension = Path.GetExtension(filePath.Trim().Trim('"'));
        string? shortcutPath = null;
        string? shortcutDescription = null;
        string targetPath;

        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (!resolver.FileExists(filePath))
            {
                return RuleRegistrationResult.Failure(RuleRegistrationError.FileNotFound, filePath);
            }

            var resolution = resolver.ResolveShortcut(filePath);
            switch (resolution.Status)
            {
                case ShortcutResolutionStatus.Invalid:
                    return RuleRegistrationResult.Failure(RuleRegistrationError.InvalidShortcut, filePath);
                case ShortcutResolutionStatus.NoFileTarget:
                    return RuleRegistrationResult.Failure(RuleRegistrationError.ShortcutWithoutExecutable, filePath);
            }

            targetPath = resolution.TargetPath!;
            shortcutPath = filePath;
            shortcutDescription = Path.GetFileNameWithoutExtension(filePath);

            if (!Path.GetExtension(targetPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return RuleRegistrationResult.Failure(RuleRegistrationError.ShortcutWithoutExecutable, targetPath);
            }
        }
        else if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            targetPath = filePath;
        }
        else
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.UnsupportedFileType, filePath);
        }

        if (!resolver.FileExists(targetPath))
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.FileNotFound, targetPath);
        }

        if (!ExecutablePath.TryCreate(resolver.Canonicalize(targetPath), out var executablePath))
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.InvalidPath, targetPath);
        }

        if (ProtectedExecutables.IsProtected(executablePath!, _protectedDirectories))
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.ProtectedExecutable, executablePath!.Value);
        }

        var displayName = shortcutDescription
            ?? resolver.GetDisplayName(executablePath!.Value)
            ?? executablePath!.FileNameWithoutExtension;

        return RuleRegistrationResult.Success(new ApplicationRule(Guid.NewGuid(), executablePath!, displayName, shortcutPath));
    }
}
