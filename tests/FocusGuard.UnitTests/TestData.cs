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

    /// <summary>UTC−3 sem horário de verão (como Brasília hoje).</summary>
    public static readonly TimeZoneInfo Brasilia = TimeZoneInfo.CreateCustomTimeZone("Test/BRT", TimeSpan.FromHours(-3), "BRT", "BRT");

    /// <summary>
    /// UTC−3 com horário de verão (+1 h) como o antigo de Brasília: começa no 1º domingo de novembro
    /// às 00:00 (00:00–00:59 não existe) e termina no 3º domingo de fevereiro às 00:00 (23:00–23:59
    /// de sábado acontece duas vezes).
    /// </summary>
    public static readonly TimeZoneInfo BrasiliaWithDst = TimeZoneInfo.CreateCustomTimeZone(
        "Test/BRT-DST",
        TimeSpan.FromHours(-3),
        "BRT com horário de verão",
        "BRT",
        "BRST",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                new DateTime(2000, 1, 1),
                new DateTime(2099, 12, 31),
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 11, 1, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 2, 3, DayOfWeek.Sunday)),
        ]);

    /// <summary>Instante a partir da hora local em <see cref="Brasilia"/> (UTC−3).</summary>
    public static DateTimeOffset BrasiliaTime(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.FromHours(-3));

    public static UnlockPolicy Protected(string password) =>
        UnlockPolicy.Create(UnlockLevel.Protected, PasswordHash.Create(password, FastIterations));
}
