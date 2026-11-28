using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.UnitTests;

internal static class TestData
{
    public const string SteamPath = @"C:\Games\Steam\steam.exe";
    public const string DiscordPath = @"C:\Apps\Discord\discord.exe";

    /// <summary>Iterações baixas para os testes não ficarem lentos (o padrão real é 600.000).</summary>
    public const int FastIterations = 1_000;

    public static ApplicationRule Rule(string path, string? name = null) =>
        new(Guid.NewGuid(), ExecutablePath.Create(path), name ?? Path.GetFileNameWithoutExtension(path));

    public static Profile Profile(string name = "Trabalho", UnlockPolicy? policy = null, params string[] paths) =>
        new(Guid.NewGuid(), name, policy ?? UnlockPolicy.Normal, paths.Select(p => Rule(p)));

    public static UnlockPolicy Protected(string password) =>
        UnlockPolicy.Create(UnlockLevel.Protected, PasswordHash.Create(password, FastIterations));
}
