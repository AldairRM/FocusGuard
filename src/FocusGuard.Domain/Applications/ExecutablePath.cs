namespace FocusGuard.Domain.Applications;

/// <summary>
/// Caminho absoluto e normalizado de um executável. A igualdade ignora maiúsculas/minúsculas,
/// como o sistema de arquivos do Windows.
/// </summary>
public sealed class ExecutablePath : IEquatable<ExecutablePath>
{
    private const string ExtendedPrefix = @"\\?\";
    private const string ExtendedUncPrefix = @"\\?\UNC\";

    private ExecutablePath(string value)
    {
        Value = value;
        FileName = Path.GetFileName(value);
        FileNameWithoutExtension = Path.GetFileNameWithoutExtension(value);
    }

    public string Value { get; }

    /// <summary>Nome do arquivo, por exemplo <c>steam.exe</c>.</summary>
    public string FileName { get; }

    /// <summary>Nome sem extensão, comparável a <c>Process.ProcessName</c>.</summary>
    public string FileNameWithoutExtension { get; }

    public static bool TryCreate(string? raw, out ExecutablePath? path)
    {
        path = null;
        var normalized = Normalize(raw);
        if (normalized is null)
        {
            return false;
        }

        path = new ExecutablePath(normalized);
        return true;
    }

    public static ExecutablePath Create(string raw) =>
        TryCreate(raw, out var path)
            ? path!
            : throw new ArgumentException($"Caminho de executável inválido: '{raw}'.", nameof(raw));

    /// <summary>
    /// Normaliza aspas, espaços, prefixos <c>\\?\</c>, separadores e segmentos relativos.
    /// Retorna <c>null</c> para caminhos vazios, relativos ou malformados.
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var candidate = raw.Trim().Trim('"').Trim();

        if (candidate.StartsWith(ExtendedUncPrefix, StringComparison.OrdinalIgnoreCase))
        {
            candidate = @"\\" + candidate[ExtendedUncPrefix.Length..];
        }
        else if (candidate.StartsWith(ExtendedPrefix, StringComparison.Ordinal))
        {
            candidate = candidate[ExtendedPrefix.Length..];
        }

        candidate = candidate.Replace('/', '\\');

        if (!IsFullyQualifiedWindowsPath(candidate) || candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        full = full.TrimEnd('\\', ' ', '.');
        if (string.IsNullOrEmpty(Path.GetFileName(full)))
        {
            return null;
        }

        return full;
    }

    private static bool IsFullyQualifiedWindowsPath(string path)
    {
        // "C:\..." ou "\\servidor\compartilhamento\...". "C:arquivo" e "\arquivo" são relativos.
        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
        {
            return true;
        }

        return path.Length > 2 && path.StartsWith(@"\\", StringComparison.Ordinal) && path[2] != '\\';
    }

    public bool Equals(ExecutablePath? other) =>
        other is not null && string.Equals(Value, other.Value, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as ExecutablePath);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Value);

    public override string ToString() => Value;

    public static bool operator ==(ExecutablePath? left, ExecutablePath? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(ExecutablePath? left, ExecutablePath? right) => !(left == right);
}
