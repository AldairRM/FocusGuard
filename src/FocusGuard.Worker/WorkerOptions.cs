using System.Security.AccessControl;
using System.Security.Principal;
using FocusGuard.Infrastructure;
using FocusGuard.Infrastructure.Pipes;

namespace FocusGuard.Worker;

/// <summary>
/// Configuração do motor a partir da linha de comando e do modo de execução.
/// <list type="bullet">
/// <item>Serviço: dados em <c>%ProgramData%\FocusGuard</c> (só SYSTEM e Administradores) e
/// <c>--owner-sid</c> obrigatório: o único usuário que pode usar os pipes.</item>
/// <item>Console (desenvolvimento): dados do usuário atual (<c>%LOCALAPPDATA%\FocusGuard</c> ou
/// <c>FOCUSGUARD_DATA_DIR</c>) e pipes só para ele.</item>
/// </list>
/// </summary>
internal sealed record WorkerOptions(bool IsService, SecurityIdentifier Owner, FocusGuardPaths Paths)
{
    public const string OwnerSidArgument = "--owner-sid";

    public static WorkerOptions Parse(IReadOnlyList<string> args, bool isService)
    {
        string? ownerSid = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i].Equals(OwnerSidArgument, StringComparison.OrdinalIgnoreCase))
            {
                ownerSid = i + 1 < args.Count ? args[i + 1] : throw new ArgumentException($"{OwnerSidArgument} exige um SID.");
                i++;
            }
            else
            {
                throw new ArgumentException($"Argumento desconhecido: {args[i]}");
            }
        }

        SecurityIdentifier owner;
        if (ownerSid is null)
        {
            if (isService)
            {
                throw new ArgumentException($"Como serviço, {OwnerSidArgument} é obrigatório (usuário que pode controlar o FocusGuard).");
            }

            owner = PipeAccess.CurrentUserSid();
        }
        else
        {
            try
            {
                owner = new SecurityIdentifier(ownerSid);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException($"SID inválido: {ownerSid}");
            }

            if (!owner.IsAccountSid())
            {
                throw new ArgumentException($"{ownerSid} não é o SID de uma conta de usuário.");
            }
        }

        var paths = isService
            ? new FocusGuardPaths(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FocusGuard"))
            : FocusGuardPaths.FromEnvironment();

        return new WorkerOptions(isService, owner, paths);
    }

    /// <summary>
    /// Cria a pasta de dados. No serviço, nova pasta recebe ACL própria (sem herança): só SYSTEM e
    /// Administradores, para que o usuário não edite o banco e enfraqueça uma sessão rigorosa.
    /// </summary>
    public void EnsureDataDirectory()
    {
        if (Directory.Exists(Paths.DataDirectory))
        {
            return;
        }

        if (!IsService)
        {
            Directory.CreateDirectory(Paths.DataDirectory);
            return;
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(sid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        new DirectoryInfo(Paths.DataDirectory).Create(security);
    }
}
