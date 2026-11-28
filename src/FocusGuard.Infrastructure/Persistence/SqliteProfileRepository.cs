using FocusGuard.Application.Persistence;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Websites;
using Microsoft.Data.Sqlite;
using static FocusGuard.Infrastructure.Persistence.SqliteMapping;

namespace FocusGuard.Infrastructure.Persistence;

public sealed class SqliteProfileRepository(SqliteDatabase database, TimeProvider time) : IProfileRepository
{
    private const string SelectProfiles = "SELECT id, name, unlock_level, password_hash FROM profiles";
    private const string SelectRules = "SELECT id, profile_id, executable_path, display_name, source_shortcut_path FROM application_rules";
    private const string SelectWebsiteRules = "SELECT id, host, include_subdomains, path, is_exception, profile_id FROM website_rules";

    public IReadOnlyList<Profile> GetAll() => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        return Load(connection, profileId: null);
    });

    public Profile? Find(Guid profileId) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        return Load(connection, profileId).FirstOrDefault();
    });

    public void Add(Profile profile) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO profiles (id, name, unlock_level, password_hash, sort_order, created_at_utc)
                VALUES ($id, $name, $level, $hash, (SELECT COALESCE(MAX(sort_order), 0) + 1 FROM profiles), $now);
                """;
            command.Parameters.AddValue("$id", ToDb(profile.Id));
            command.Parameters.AddValue("$name", profile.Name);
            command.Parameters.AddValue("$level", (int)profile.UnlockPolicy.Level);
            command.Parameters.AddValue("$hash", profile.UnlockPolicy.Password?.Encoded);
            command.Parameters.AddValue("$now", ToDb(time.GetUtcNow()));
            command.ExecuteNonQuery();
        }

        foreach (var rule in profile.ApplicationRules)
        {
            InsertRule(connection, transaction, profile.Id, rule);
        }

        foreach (var rule in profile.WebsiteRules)
        {
            InsertWebsiteRule(connection, transaction, profile.Id, rule);
        }

        transaction.Commit();
        return 0;
    });

    public void Update(Profile profile) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE profiles SET name = $name, unlock_level = $level, password_hash = $hash WHERE id = $id;";
        command.Parameters.AddValue("$id", ToDb(profile.Id));
        command.Parameters.AddValue("$name", profile.Name);
        command.Parameters.AddValue("$level", (int)profile.UnlockPolicy.Level);
        command.Parameters.AddValue("$hash", profile.UnlockPolicy.Password?.Encoded);
        return command.ExecuteNonQuery();
    });

    public bool Delete(Guid profileId) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM profiles WHERE id = $id;";
        command.Parameters.AddValue("$id", ToDb(profileId));
        return command.ExecuteNonQuery() > 0;
    });

    public void AddApplicationRule(Guid profileId, ApplicationRule rule) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        InsertRule(connection, transaction: null, profileId, rule);
        return 0;
    });

    public bool RemoveApplicationRule(Guid profileId, Guid ruleId) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM application_rules WHERE id = $id AND profile_id = $profileId;";
        command.Parameters.AddValue("$id", ToDb(ruleId));
        command.Parameters.AddValue("$profileId", ToDb(profileId));
        return command.ExecuteNonQuery() > 0;
    });

    public void AddWebsiteRule(Guid profileId, WebsiteRule rule) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        InsertWebsiteRule(connection, transaction: null, profileId, rule);
        return 0;
    });

    public bool RemoveWebsiteRule(Guid profileId, Guid ruleId) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM website_rules WHERE id = $id AND profile_id = $profileId;";
        command.Parameters.AddValue("$id", ToDb(ruleId));
        command.Parameters.AddValue("$profileId", ToDb(profileId));
        return command.ExecuteNonQuery() > 0;
    });

    private void InsertWebsiteRule(SqliteConnection connection, SqliteTransaction? transaction, Guid profileId, WebsiteRule rule)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO website_rules (id, profile_id, host, include_subdomains, path, is_exception, created_at_utc)
            VALUES ($ruleId, $profileId, $host, $subdomains, $path, $exception, $now);
            """;
        command.Parameters.AddWebsiteRuleValues(rule);
        command.Parameters.AddValue("$profileId", ToDb(profileId));
        command.Parameters.AddValue("$now", ToDb(time.GetUtcNow()));
        command.ExecuteNonQuery();
    }

    private void InsertRule(SqliteConnection connection, SqliteTransaction? transaction, Guid profileId, ApplicationRule rule)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO application_rules (id, profile_id, executable_path, display_name, source_shortcut_path, created_at_utc)
            VALUES ($id, $profileId, $path, $name, $shortcut, $now);
            """;
        command.Parameters.AddValue("$id", ToDb(rule.Id));
        command.Parameters.AddValue("$profileId", ToDb(profileId));
        command.Parameters.AddValue("$path", rule.ExecutablePath.Value);
        command.Parameters.AddValue("$name", rule.DisplayName);
        command.Parameters.AddValue("$shortcut", rule.SourceShortcutPath);
        command.Parameters.AddValue("$now", ToDb(time.GetUtcNow()));
        command.ExecuteNonQuery();
    }

    private static List<Profile> Load(SqliteConnection connection, Guid? profileId)
    {
        var filter = profileId is null ? "" : " WHERE id = $id";
        var rulesFilter = profileId is null ? "" : " WHERE profile_id = $id";

        var rulesByProfile = new Dictionary<Guid, List<ApplicationRule>>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = SelectRules + rulesFilter + " ORDER BY created_at_utc, rowid;";
            if (profileId is not null)
            {
                command.Parameters.AddValue("$id", ToDb(profileId.Value));
            }

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var rule = ReadRule(reader, idOrdinal: 0, pathOrdinal: 2, nameOrdinal: 3, shortcutOrdinal: 4);
                if (rule is null)
                {
                    continue;
                }

                var owner = ReadGuid(reader, 1);
                if (!rulesByProfile.TryGetValue(owner, out var list))
                {
                    rulesByProfile[owner] = list = [];
                }

                list.Add(rule);
            }
        }

        var sitesByProfile = new Dictionary<Guid, List<WebsiteRule>>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = SelectWebsiteRules + rulesFilter + " ORDER BY created_at_utc, rowid;";
            if (profileId is not null)
            {
                command.Parameters.AddValue("$id", ToDb(profileId.Value));
            }

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (ReadWebsiteRule(reader, 0) is not { } rule)
                {
                    continue;
                }

                var owner = ReadGuid(reader, 5);
                if (!sitesByProfile.TryGetValue(owner, out var list))
                {
                    sitesByProfile[owner] = list = [];
                }

                list.Add(rule);
            }
        }

        var profiles = new List<Profile>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = SelectProfiles + filter + " ORDER BY sort_order, created_at_utc, name;";
            if (profileId is not null)
            {
                command.Parameters.AddValue("$id", ToDb(profileId.Value));
            }

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = ReadGuid(reader, 0);
                profiles.Add(new Profile(
                    id,
                    reader.GetString(1),
                    ReadPolicy(reader.GetInt64(2), ReadNullableString(reader, 3)),
                    rulesByProfile.GetValueOrDefault(id) ?? [],
                    sitesByProfile.GetValueOrDefault(id) ?? []));
            }
        }

        return profiles;
    }
}
