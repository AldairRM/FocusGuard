using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FocusGuard.Infrastructure.Pipes;

/// <summary>
/// Quem pode usar os pipes do motor. A ACL do pipe concede leitura/escrita só a esses usuários e nega
/// acesso pela rede; o servidor ainda confere a identidade de cada cliente antes do primeiro comando.
/// No serviço, é o usuário dono da instalação (<c>--owner-sid</c>); em modo console, o usuário atual.
/// </summary>
public sealed class PipeAccess
{
    public PipeAccess(IEnumerable<SecurityIdentifier> allowedClients)
    {
        ArgumentNullException.ThrowIfNull(allowedClients);
        AllowedClients = [.. allowedClients.Distinct()];
        if (AllowedClients.Count == 0)
        {
            throw new ArgumentException("Informe pelo menos um usuário autorizado.", nameof(allowedClients));
        }
    }

    public IReadOnlyList<SecurityIdentifier> AllowedClients { get; }

    public static PipeAccess CurrentUser() => new([CurrentUserSid()]);

    public bool IsAllowed(SecurityIdentifier? user) => user is not null && AllowedClients.Contains(user);

    public static SecurityIdentifier CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new InvalidOperationException("Não foi possível obter o usuário atual.");
    }

    internal PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();

        // O próprio processo do motor (SYSTEM no serviço) precisa criar novas instâncias do pipe.
        security.AddAccessRule(new PipeAccessRule(CurrentUserSid(), PipeAccessRights.FullControl, AccessControlType.Allow));
        foreach (var client in AllowedClients)
        {
            security.AddAccessRule(new PipeAccessRule(client, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        }

        // Pipes são acessíveis pela rede (SMB) por padrão; o motor é estritamente local.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }
}
