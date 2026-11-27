namespace FocusGuard.Application.Rules;

/// <summary>Acesso ao sistema de arquivos e a atalhos do Windows para cadastro de programas.</summary>
public interface IExecutableResolver
{
    /// <summary>Lê o destino de um atalho <c>.lnk</c> sem executá-lo.</summary>
    ShortcutResolution ResolveShortcut(string shortcutPath);

    bool FileExists(string path);

    /// <summary>Forma canônica do caminho (por exemplo, expande nomes curtos 8.3).</summary>
    string Canonicalize(string path);

    /// <summary>Nome amigável do executável (descrição do arquivo), se houver.</summary>
    string? GetDisplayName(string executablePath);
}

public enum ShortcutResolutionStatus
{
    Resolved,

    /// <summary>Arquivo de atalho ausente ou corrompido.</summary>
    Invalid,

    /// <summary>Atalho sem caminho de arquivo (MS Store/AUMID, instalador anunciado, URL).</summary>
    NoFileTarget,
}

public sealed record ShortcutResolution(ShortcutResolutionStatus Status, string? TargetPath = null, string? Description = null)
{
    public static ShortcutResolution Invalid { get; } = new(ShortcutResolutionStatus.Invalid);

    public static ShortcutResolution NoFileTarget { get; } = new(ShortcutResolutionStatus.NoFileTarget);
}
