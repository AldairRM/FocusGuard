using FocusGuard.Domain.Websites;

namespace FocusGuard.Desktop.ViewModels;

public sealed class WebsiteRuleItem(WebsiteRule rule)
{
    public Guid Id => rule.Id;

    public bool IsException => rule.IsException;

    public string Pattern => rule.IncludeSubdomains ? rule.Pattern : $"{rule.Pattern} (somente este endereço)";

    public string KindText => rule.IsException ? "Exceção: liberado neste perfil" : "Bloqueado";

    public string ScopeText => rule.IncludeSubdomains ? "Inclui subdomínios (ex.: www., m.)" : "Sem subdomínios";

    public string AccessibleName => $"{rule.Pattern}, {KindText}, {ScopeText}";
}
