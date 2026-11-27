namespace FocusGuard.Domain.Applications;

/// <summary>
/// Conjunto imutável de regras de programas com busca por caminho exato (sem distinção de caixa).
/// O nome do arquivo serve apenas como pré-filtro barato; a decisão de bloqueio exige o caminho.
/// </summary>
public sealed class ApplicationRuleSet
{
    private readonly Dictionary<ExecutablePath, ApplicationRule> _byPath;
    private readonly HashSet<string> _fileNamesWithoutExtension;

    public ApplicationRuleSet(IEnumerable<ApplicationRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        _byPath = [];
        foreach (var rule in rules)
        {
            _byPath.TryAdd(rule.ExecutablePath, rule);
        }

        _fileNamesWithoutExtension = new HashSet<string>(
            _byPath.Keys.Select(p => p.FileNameWithoutExtension),
            StringComparer.OrdinalIgnoreCase);
    }

    public static ApplicationRuleSet Empty { get; } = new([]);

    public IReadOnlyCollection<ApplicationRule> Rules => _byPath.Values;

    public bool IsEmpty => _byPath.Count == 0;

    /// <summary>
    /// Indica se algum processo com esse nome pode corresponder a uma regra.
    /// Aceita <c>steam</c> ou <c>steam.exe</c>.
    /// </summary>
    public bool IsCandidateName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        return _fileNamesWithoutExtension.Contains(name);
    }

    /// <summary>Retorna a regra cujo caminho é idêntico ao do processo, ou <c>null</c>.</summary>
    public ApplicationRule? Match(string? processExecutablePath)
    {
        if (!ExecutablePath.TryCreate(processExecutablePath, out var path))
        {
            return null;
        }

        return _byPath.GetValueOrDefault(path!);
    }
}
