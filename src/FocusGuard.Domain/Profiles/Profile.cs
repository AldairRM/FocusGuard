using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;

namespace FocusGuard.Domain.Profiles;

/// <summary>Perfil independente (Trabalho, Estudos…) com seus programas, sites e política de desbloqueio.</summary>
public sealed class Profile
{
    public const int MaxNameLength = 60;

    public Profile(
        Guid id,
        string name,
        UnlockPolicy unlockPolicy,
        IEnumerable<ApplicationRule> applicationRules,
        IEnumerable<WebsiteRule>? websiteRules = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("O ID do perfil não pode ser vazio.", nameof(id));
        }

        ArgumentNullException.ThrowIfNull(unlockPolicy);
        ArgumentNullException.ThrowIfNull(applicationRules);

        Id = id;
        Name = TryNormalizeName(name) ?? throw new ArgumentException("Nome de perfil inválido.", nameof(name));
        UnlockPolicy = unlockPolicy;
        ApplicationRules = [.. applicationRules];
        WebsiteRules = [.. websiteRules ?? []];
    }

    public Guid Id { get; }

    public string Name { get; }

    public UnlockPolicy UnlockPolicy { get; }

    public IReadOnlyList<ApplicationRule> ApplicationRules { get; }

    /// <summary>Sites bloqueados e exceções (que só liberam o que este perfil bloqueia).</summary>
    public IReadOnlyList<WebsiteRule> WebsiteRules { get; }

    /// <summary>Há algo para bloquear: um programa ou um site (exceções sozinhas não bloqueiam nada).</summary>
    public bool HasBlockingRules => ApplicationRules.Count > 0 || WebsiteRules.Any(r => !r.IsException);

    /// <summary>Remove espaços extras; retorna <c>null</c> se vazio, longo demais ou com caracteres de controle.</summary>
    public static string? TryNormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var normalized = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length > MaxNameLength || normalized.Any(char.IsControl) ? null : normalized;
    }

    public ApplicationRule? FindRule(ExecutablePath path) =>
        ApplicationRules.FirstOrDefault(r => r.ExecutablePath == path);

    public WebsiteRule? FindWebsiteRule(WebsiteRule target) => WebsiteRules.FirstOrDefault(r => r.HasSameTarget(target));

    public Profile WithName(string name) => new(Id, name, UnlockPolicy, ApplicationRules, WebsiteRules);

    public Profile WithUnlockPolicy(UnlockPolicy policy) => new(Id, Name, policy, ApplicationRules, WebsiteRules);

    public Profile WithRules(IEnumerable<ApplicationRule> rules) => new(Id, Name, UnlockPolicy, rules, WebsiteRules);

    public Profile WithWebsiteRules(IEnumerable<WebsiteRule> rules) => new(Id, Name, UnlockPolicy, ApplicationRules, rules);
}
