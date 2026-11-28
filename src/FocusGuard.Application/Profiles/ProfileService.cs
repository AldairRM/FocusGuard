using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;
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
    public RuleRegistrationResult AddApplicationRule(Guid profileId, string filePath)
    {
        RuleRegistrationResult result;
        lock (_gate)
        {
            var profile = repository.Find(profileId);
            if (profile is null)
            {
                return RuleRegistrationResult.Failure(RuleRegistrationError.ProfileNotFound);
            }

            result = registration.CreateRule(filePath);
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

    /// <summary>Programas em execução que podem ser cadastrados (sem duplicatas e sem executáveis protegidos).</summary>
    public IReadOnlyList<RunningApplicationCandidate> GetRunningApplications(Guid profileId)
    {
        var profile = repository.Find(profileId);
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
                    profile?.FindRule(p.Key) is not null))
                .OrderByDescending(c => c.HasVisibleWindow)
                .ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    // Chamado sob _gate.
    private bool NameInUse(string name, Guid? exceptId) =>
        repository.GetAll().Any(p => p.Id != exceptId && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private void RaiseChanged() => ProfilesChanged?.Invoke(this, EventArgs.Empty);
}
