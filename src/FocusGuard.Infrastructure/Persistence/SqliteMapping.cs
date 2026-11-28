using System.Globalization;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;
using Microsoft.Data.Sqlite;

namespace FocusGuard.Infrastructure.Persistence;

/// <summary>Conversões entre colunas SQLite e tipos de domínio. Datas em milissegundos Unix (UTC).</summary>
internal static class SqliteMapping
{
    public static string ToDb(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    public static long ToDb(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    public static Guid ReadGuid(SqliteDataReader reader, int ordinal) =>
        Guid.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);

    public static DateTimeOffset ReadTime(SqliteDataReader reader, int ordinal) =>
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(ordinal));

    public static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static object DbValue(object? value) => value ?? DBNull.Value;

    /// <summary>
    /// Nível desconhecido (versão mais nova) ou nível Protegido com hash ilegível viram Rigoroso:
    /// na dúvida, a sessão não pode ser encerrada antes do fim, mas expira normalmente.
    /// </summary>
    public static UnlockPolicy ReadPolicy(long level, string? passwordHash)
    {
        var unlockLevel = (UnlockLevel)level;
        if (!Enum.IsDefined(unlockLevel))
        {
            return UnlockPolicy.Create(UnlockLevel.Strict);
        }

        if (unlockLevel == UnlockLevel.Protected)
        {
            return PasswordHash.TryParse(passwordHash, out var hash)
                ? UnlockPolicy.Create(unlockLevel, hash)
                : UnlockPolicy.Create(UnlockLevel.Strict);
        }

        return UnlockPolicy.Create(unlockLevel);
    }

    /// <summary>Lê uma regra; linhas com caminho inválido são ignoradas (retorna <c>null</c>).</summary>
    public static ApplicationRule? ReadRule(SqliteDataReader reader, int idOrdinal, int pathOrdinal, int nameOrdinal, int shortcutOrdinal)
    {
        if (!ExecutablePath.TryCreate(reader.GetString(pathOrdinal), out var path))
        {
            return null;
        }

        return new ApplicationRule(ReadGuid(reader, idOrdinal), path!, reader.GetString(nameOrdinal), ReadNullableString(reader, shortcutOrdinal));
    }

    public static void AddValue(this SqliteParameterCollection parameters, string name, object? value) =>
        parameters.AddWithValue(name, DbValue(value));
}
