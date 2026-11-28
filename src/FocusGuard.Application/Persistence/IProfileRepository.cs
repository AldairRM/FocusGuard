using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Websites;

namespace FocusGuard.Application.Persistence;

/// <summary>Armazenamento de perfis e suas regras. Falhas de armazenamento lançam <see cref="StorageException"/>.</summary>
public interface IProfileRepository
{
    IReadOnlyList<Profile> GetAll();

    Profile? Find(Guid profileId);

    void Add(Profile profile);

    /// <summary>Atualiza nome e política de desbloqueio (as regras têm operações próprias).</summary>
    void Update(Profile profile);

    bool Delete(Guid profileId);

    void AddApplicationRule(Guid profileId, ApplicationRule rule);

    bool RemoveApplicationRule(Guid profileId, Guid ruleId);

    void AddWebsiteRule(Guid profileId, WebsiteRule rule);

    bool RemoveWebsiteRule(Guid profileId, Guid ruleId);
}

/// <summary>Falha ao ler ou gravar dados locais (arquivo bloqueado, corrompido, disco cheio…).</summary>
public sealed class StorageException : Exception
{
    public StorageException()
    {
    }

    public StorageException(string message)
        : base(message)
    {
    }

    public StorageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
