using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application.Profiles;

public enum ProfileError
{
    None,
    NotFound,
    InvalidName,
    DuplicateName,
    PasswordRequired,
    PasswordTooShort,

    /// <summary>Alteração enfraqueceria um perfil com sessão rigorosa ativa.</summary>
    BlockedByStrictSession,

    /// <summary>O perfil tem sessão ativa (exclusão).</summary>
    HasActiveSession,

    /// <summary>Deve existir pelo menos um perfil.</summary>
    LastProfile,
}

public sealed record ProfileResult(ProfileError Error, Profile? Profile = null)
{
    public bool Succeeded => Error == ProfileError.None;

    public static ProfileResult Ok(Profile? profile = null) => new(ProfileError.None, profile);

    public static ProfileResult Fail(ProfileError error) => new(error);
}

public enum WebsiteRuleError
{
    None,
    ProfileNotFound,
    RuleNotFound,

    /// <summary>Texto não reconhecido como site; <see cref="WebsiteRuleResult.Detail"/> explica.</summary>
    InvalidPattern,
    AlreadyRegistered,

    /// <summary>Com sessão rigorosa: criar exceção ou remover bloqueio enfraqueceria o perfil.</summary>
    BlockedByStrictSession,
}

public sealed record WebsiteRuleResult(WebsiteRuleError Error, WebsiteRule? Rule = null, string? Detail = null)
{
    public bool Succeeded => Error == WebsiteRuleError.None;
}

/// <summary>Programa em execução que pode ser cadastrado.</summary>
public sealed record RunningApplicationCandidate(ExecutablePath ExecutablePath, string DisplayName, bool HasVisibleWindow, bool AlreadyInProfile);

/// <summary>
/// CRUD de perfis e regras. Edições nunca alteram sessões em andamento (elas usam snapshot), e
/// alterações que enfraquecem um perfil com sessão rigorosa ativa são recusadas aqui, não só na UI.
/// </summary>
public sealed class ProfileService(
    IProfileRepository repository,
    RuleRegistrationService registration,
    BlockingEngine engine,
    IProcessController processes,
    UnlockOptions options,
    ILogger<ProfileService> logger)
{
    private readonly Lock _gate = new();

    /// <summary>Perfis ou regras alterados.</summary>
    public event EventHandler? ProfilesChanged;

    public IReadOnlyList<Profile> GetProfiles() => repository.GetAll();

    public Profile? Find(Guid profileId) => repository.Find(profileId);

    /// <summary>Verdadeiro se há sessão de nível Rigoroso ativa para o perfil.</summary>
    public bool IsLockedByStrictSession(Guid profileId) =>
        engine.ActiveSessions.Any(s => s.ProfileId == profileId && s.UnlockPolicy.Level == UnlockLevel.Strict);

    public ProfileResult Create(string name)
    {
        Profile profile;
        lock (_gate)
        {
            var normalized = Profile.TryNormalizeName(name);
            if (normalized is null)
            {
                return ProfileResult.Fail(ProfileError.InvalidName);
            }

            if (NameInUse(normalized, exceptId: null))
            {
                return ProfileResult.Fail(ProfileError.DuplicateName);
            }

            profile = new Profile(Guid.NewGuid(), normalized, UnlockPolicy.Normal, []);
            repository.Add(profile);
        }

        logger.LogInformation("Perfil {ProfileId} criado.", profile.Id);
        RaiseChanged();
        return ProfileResult.Ok(profile);
    }

    public ProfileResult Rename(Guid profileId, string name)
    {
        Profile updated;
        lock (_gate)
        {
            var profile = repository.Find(profileId);
            if (profile is null)
            {
                return ProfileResult.Fail(ProfileError.NotFound);
            }

            var normalized = Profile.TryNormalizeName(name);
            if (normalized is null)
            {
                return ProfileResult.Fail(ProfileError.InvalidName);
            }

            if (NameInUse(normalized, profileId))
            {
                return ProfileResult.Fail(ProfileError.DuplicateName);
            }

            updated = profile.WithName(normalized);
            repository.Update(updated);
        }

        RaiseChanged();
        return ProfileResult.Ok(updated);
    }

    public ProfileResult Delete(Guid profileId)
    {
        lock (_gate)
        {
            if (repository.Find(profileId) is null)
            {
                return ProfileResult.Fail(ProfileError.NotFound);
            }

            if (engine.ActiveSessions.Any(s => s.ProfileId == profileId))
            {
                return ProfileResult.Fail(ProfileError.HasActiveSession);
            }

            if (repository.GetAll().Count <= 1)
            {
                return ProfileResult.Fail(ProfileError.LastProfile);
            }

            repository.Delete(profileId);
        }

        logger.LogInformation("Perfil {ProfileId} excluído.", profileId);
        RaiseChanged();
        return ProfileResult.Ok();
    }

    /// <summary>
    /// Define o nível de desbloqueio. No nível Protegido, <paramref name="newPassword"/> nulo mantém a
    /// senha atual (se houver). Gerar o hash é lento de propósito: chame fora da thread de UI.
    /// </summary>
    public ProfileResult SetUnlockPolicy(Guid profileId, UnlockLevel level, string? newPassword = null)
    {
        Profile updated;
        lock (_gate)
        {
            var profile = repository.Find(profileId);
            if (profile is null)
            {
                return ProfileResult.Fail(ProfileError.NotFound);
            }

            UnlockPolicy policy;
            if (level == UnlockLevel.Protected)
            {
                if (newPassword is null)
                {
                    if (profile.UnlockPolicy.Password is null)
                    {
                        return ProfileResult.Fail(ProfileError.PasswordRequired);
                    }

                    policy = profile.UnlockPolicy.Level == UnlockLevel.Protected
                        ? profile.UnlockPolicy
                        : UnlockPolicy.Create(level, profile.UnlockPolicy.Password);
                }
                else if (!PasswordHash.IsAcceptablePassword(newPassword))
                {
                    return ProfileResult.Fail(ProfileError.PasswordTooShort);
                }
                else
                {
                    policy = UnlockPolicy.Create(level, PasswordHash.Create(newPassword, options.PasswordHashIterations));
                }
            }
            else
            {
                policy = UnlockPolicy.Create(level);
            }

            if (IsLockedByStrictSession(profileId) && policy.Level != UnlockLevel.Strict)
            {
                return ProfileResult.Fail(ProfileError.BlockedByStrictSession);
            }

            updated = profile.WithUnlockPolicy(policy);
            repository.Update(updated);
        }

        logger.LogInformation("Perfil {ProfileId}: nível de desbloqueio {Level}.", profileId, level);
        RaiseChanged();
        return ProfileResult.Ok(updated);
    }

    /// <summary>
    /// Cadastra um <c>.exe</c> ou <c>.lnk</c>. Permitido durante sessões (reforça o perfil), mas só vale
    /// a partir da próxima sessão: a sessão em andamento usa o snapshot do início.
    /// </summary>
    public RuleRegistrationResult AddApplicationRule(Guid profileId, string filePath) =>
        AddRule(profileId, () => registration.CreateRule(filePath));

    /// <summary>
    /// Cadastra um executável já resolvido pelo painel. O atalho é lido no contexto do usuário (o
    /// motor roda como serviço e veria outro perfil); aqui só se aceita <c>.exe</c>, revalidado como
    /// em <see cref="AddApplicationRule"/>. Nome e atalho de origem são apenas para exibição.
    /// </summary>
    public RuleRegistrationResult AddResolvedApplicationRule(Guid profileId, string executablePath, string? displayName, string? sourceShortcutPath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.InvalidPath);
        }

        if (!Path.GetExtension(executablePath.Trim().Trim('"')).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return RuleRegistrationResult.Failure(RuleRegistrationError.UnsupportedFileType, executablePath);
        }

        return AddRule(profileId, () =>
        {
            var result = registration.CreateRule(executablePath);
            if (!result.Succeeded)
            {
                return result;
            }

            var rule = result.Rule!;
            var name = IsDisplayText(displayName, MaxDisplayNameLength) ? displayName!.Trim() : rule.DisplayName;
            var shortcut = IsDisplayText(sourceShortcutPath, MaxShortcutPathLength)
                && Path.IsPathFullyQualified(sourceShortcutPath!)
                && sourceShortcutPath!.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? sourceShortcutPath
                    : null;
            return RuleRegistrationResult.Success(new ApplicationRule(rule.Id, rule.ExecutablePath, name, shortcut));
        });
    }

    private const int MaxDisplayNameLength = 200;
    private const int MaxShortcutPathLength = 1024;

    private static bool IsDisplayText(string? text, int maxLength) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= maxLength && !text.Any(char.IsControl);

    private RuleRegistrationResult AddRule(Guid profileId, Func<RuleRegistrationResult> create)
    {
        RuleRegistrationResult result;
        lock (_gate)
        {
            var profile = repository.Find(profileId);
            if (profile is null)
            {
                return RuleRegistrationResult.Failure(RuleRegistrationError.ProfileNotFound);
            }

            result = create();
            if (!result.Succeeded)
            {
                logger.LogInformation("Cadastro recusado ({Error}).", result.Error);
                return result;
            }

            var existing = profile.FindRule(result.Rule!.ExecutablePath);
            if (existing is not null)
            {
                return new RuleRegistrationResult(RuleRegistrationError.AlreadyRegistered, existing);
            }

            repository.AddApplicationRule(profileId, result.Rule);
        }

        logger.LogInformation("Programa cadastrado no perfil {ProfileId}: {DisplayName}.", profileId, result.Rule.DisplayName);
        RaiseChanged();
        return result;
    }

    /// <summary>Remove uma regra. Recusado se o perfil tem sessão rigorosa ativa.</summary>
    public ProfileResult RemoveApplicationRule(Guid profileId, Guid ruleId)
    {
        lock (_gate)
        {
            var profile = repository.Find(profileId);
            if (profile is null || profile.ApplicationRules.All(r => r.Id != ruleId))
            {
                return ProfileResult.Fail(ProfileError.NotFound);
            }

            if (IsLockedByStrictSession(profileId))
            {
                return ProfileResult.Fail(ProfileError.BlockedByStrictSession);
            }

            repository.RemoveApplicationRule(profileId, ruleId);
        }

        RaiseChanged();
        return ProfileResult.Ok();
    }

    /// <summary>
    /// Cadastra um site bloqueado ou uma exceção. Bloqueios são sempre permitidos (reforçam o perfil);
    /// exceções são recusadas durante sessão rigorosa do perfil. Vale a partir da próxima sessão.
    /// </summary>
    public WebsiteRuleResult AddWebsiteRule(Guid profileId, string pattern, bool includeSubdomains, bool isException)
    {
        WebsiteRule rule;
        lock (_gate)
        {
            var profile = repository.Find(profileId);
            if (profile is null)
            {
                return new WebsiteRuleResult(WebsiteRuleError.ProfileNotFound);
            }

            if (!WebsitePattern.TryParse(pattern, out var host, out var path, out var forceSubdomains, out var error))
            {
                return new WebsiteRuleResult(WebsiteRuleError.InvalidPattern, Detail: error);
            }

            rule = new WebsiteRule(Guid.NewGuid(), host, includeSubdomains || forceSubdomains, path, isException);
            if (profile.FindWebsiteRule(rule) is { } existing)
            {
                return new WebsiteRuleResult(WebsiteRuleError.AlreadyRegistered, existing);
            }

            if (isException && IsLockedByStrictSession(profileId))
            {
                return new WebsiteRuleResult(WebsiteRuleError.BlockedByStrictSession);
            }

            repository.AddWebsiteRule(profileId, rule);
        }

        logger.LogInformation("Site cadastrado no perfil {ProfileId} (exceção: {IsException}).", profileId, rule.IsException);
        RaiseChanged();
        return new WebsiteRuleResult(WebsiteRuleError.None, rule);
    }

    /// <summary>Remove um site. Remover um bloqueio é recusado durante sessão rigorosa; remover exceção, não.</summary>
    public WebsiteRuleResult RemoveWebsiteRule(Guid profileId, Guid ruleId)
    {
        lock (_gate)
        {
            var rule = repository.Find(profileId)?.WebsiteRules.FirstOrDefault(r => r.Id == ruleId);
            if (rule is null)
            {
                return new WebsiteRuleResult(WebsiteRuleError.RuleNotFound);
            }

            if (!rule.IsException && IsLockedByStrictSession(profileId))
            {
                return new WebsiteRuleResult(WebsiteRuleError.BlockedByStrictSession, rule);
            }

            repository.RemoveWebsiteRule(profileId, ruleId);
        }

        RaiseChanged();
        return new WebsiteRuleResult(WebsiteRuleError.None);
    }

    /// <summary>Programas em execução que podem ser cadastrados (sem duplicatas e sem executáveis protegidos).</summary>
    public IReadOnlyList<RunningApplicationCandidate> GetRunningApplications(Guid profileId)
    {
        var profile = repository.Find(profileId);
        return FindRunningApplications(processes, registration, path => profile?.FindRule(path) is not null);
    }

    /// <summary>
    /// Lista os programas em execução que podem ser cadastrados. Usado também pelo painel, que roda
    /// no contexto do usuário (o serviço não enxerga as janelas da sessão do usuário).
    /// </summary>
    public static IReadOnlyList<RunningApplicationCandidate> FindRunningApplications(
        IProcessController processes,
        RuleRegistrationService registration,
        Func<ExecutablePath, bool> isInProfile)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(isInProfile);

        var byPath = new Dictionary<ExecutablePath, bool>();
        foreach (var app in processes.GetRunningApplications())
        {
            if (app.ProcessId == Environment.ProcessId
                || !ExecutablePath.TryCreate(app.ExecutablePath, out var path)
                || registration.IsProtected(path!))
            {
                continue;
            }

            byPath[path!] = byPath.GetValueOrDefault(path!) || app.HasVisibleWindow;
        }

        return
        [
            .. byPath
                .Select(p => new RunningApplicationCandidate(
                    p.Key,
                    registration.GetDisplayName(p.Key) ?? p.Key.FileNameWithoutExtension,
                    p.Value,
                    isInProfile(p.Key)))
                .OrderByDescending(c => c.HasVisibleWindow)
                .ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    // Chamado sob _gate.
    private bool NameInUse(string name, Guid? exceptId) =>
        repository.GetAll().Any(p => p.Id != exceptId && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private void RaiseChanged() => ProfilesChanged?.Invoke(this, EventArgs.Empty);
}
