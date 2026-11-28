using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;
using Microsoft.Extensions.Logging;
using static FocusGuard.Infrastructure.Persistence.SqliteMapping;

namespace FocusGuard.Infrastructure.Persistence;

public sealed class SqliteSessionRepository(SqliteDatabase database, ILogger<SqliteSessionRepository> logger) : ISessionRepository
{
    private const int KindTimer = 0;
    private const int KindSchedule = 1;

    public void Add(FocusSession session) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO focus_sessions
                    (id, profile_id, profile_name, kind, started_at_utc, ends_at_utc, unlock_level, password_hash, schedule_id, occurrence_start_utc)
                VALUES
                    ($id, (SELECT id FROM profiles WHERE id = $profileId), $profileName, $kind, $start, $end, $level, $hash, $scheduleId, $occurrence);
                """;
            command.Parameters.AddValue("$id", ToDb(session.Id));
            command.Parameters.AddValue("$profileId", ToDb(session.ProfileId));
            command.Parameters.AddValue("$profileName", session.ProfileName);
            command.Parameters.AddValue("$start", ToDb(session.StartedAtUtc));
            command.Parameters.AddValue("$end", ToDb(session.EndsAtUtc));
            command.Parameters.AddValue("$level", (int)session.UnlockPolicy.Level);
            command.Parameters.AddValue("$hash", session.UnlockPolicy.Password?.Encoded);
            command.Parameters.AddValue("$kind", session.IsScheduled ? KindSchedule : KindTimer);
            command.Parameters.AddValue("$scheduleId", session.Schedule is { } origin ? ToDb(origin.ScheduleId) : null);
            command.Parameters.AddValue("$occurrence", session.Schedule is { } o ? ToDb(o.OccurrenceStartUtc) : null);
            command.ExecuteNonQuery();
        }

        foreach (var rule in session.Rules.Rules)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO session_application_rules (session_id, rule_id, executable_path, display_name, source_shortcut_path)
                VALUES ($sessionId, $ruleId, $path, $name, $shortcut);
                """;
            command.Parameters.AddValue("$sessionId", ToDb(session.Id));
            command.Parameters.AddValue("$ruleId", ToDb(rule.Id));
            command.Parameters.AddValue("$path", rule.ExecutablePath.Value);
            command.Parameters.AddValue("$name", rule.DisplayName);
            command.Parameters.AddValue("$shortcut", rule.SourceShortcutPath);
            command.ExecuteNonQuery();
        }

        foreach (var rule in session.WebsiteRules)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO session_website_rules (session_id, rule_id, host, include_subdomains, path, is_exception)
                VALUES ($sessionId, $ruleId, $host, $subdomains, $path, $exception);
                """;
            command.Parameters.AddValue("$sessionId", ToDb(session.Id));
            command.Parameters.AddWebsiteRuleValues(rule);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return 0;
    });

    public IReadOnlyList<FocusSession> GetUnfinished() => SqliteDatabase.Run<IReadOnlyList<FocusSession>>(() =>
    {
        using var connection = database.Open();

        var rulesBySession = new Dictionary<Guid, List<ApplicationRule>>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT r.rule_id, r.session_id, r.executable_path, r.display_name, r.source_shortcut_path
                FROM session_application_rules r
                JOIN focus_sessions s ON s.id = r.session_id
                WHERE s.ended_at_utc IS NULL
                ORDER BY r.rowid;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var rule = ReadRule(reader, idOrdinal: 0, pathOrdinal: 2, nameOrdinal: 3, shortcutOrdinal: 4);
                if (rule is null)
                {
                    continue;
                }

                var sessionId = ReadGuid(reader, 1);
                if (!rulesBySession.TryGetValue(sessionId, out var list))
                {
                    rulesBySession[sessionId] = list = [];
                }

                list.Add(rule);
            }
        }

        var sitesBySession = new Dictionary<Guid, List<WebsiteRule>>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT r.rule_id, r.host, r.include_subdomains, r.path, r.is_exception, r.session_id
                FROM session_website_rules r
                JOIN focus_sessions s ON s.id = r.session_id
                WHERE s.ended_at_utc IS NULL
                ORDER BY r.rowid;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (ReadWebsiteRule(reader, 0) is not { } rule)
                {
                    continue;
                }

                var sessionId = ReadGuid(reader, 5);
                if (!sitesBySession.TryGetValue(sessionId, out var list))
                {
                    sitesBySession[sessionId] = list = [];
                }

                list.Add(rule);
            }
        }

        var sessions = new List<FocusSession>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT id, profile_id, profile_name, started_at_utc, ends_at_utc, unlock_level, password_hash, schedule_id, occurrence_start_utc
                FROM focus_sessions
                WHERE ended_at_utc IS NULL
                ORDER BY started_at_utc;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = ReadGuid(reader, 0);
                try
                {
                    sessions.Add(FocusSession.Restore(
                        id,
                        reader.IsDBNull(1) ? Guid.Empty : ReadGuid(reader, 1),
                        reader.GetString(2),
                        ReadTime(reader, 3),
                        ReadTime(reader, 4),
                        rulesBySession.GetValueOrDefault(id) ?? [],
                        ReadPolicy(reader.GetInt64(5), ReadNullableString(reader, 6)),
                        reader.IsDBNull(7) || reader.IsDBNull(8) ? null : new ScheduleOrigin(ReadGuid(reader, 7), ReadTime(reader, 8)),
                        sitesBySession.GetValueOrDefault(id) ?? []));
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    logger.LogWarning(ex, "Sessão {SessionId} persistida com dados inválidos foi ignorada.", id);
                }
            }
        }

        return sessions;
    });

    public void MarkEnded(Guid sessionId, SessionEndReason reason, DateTimeOffset endedAtUtc) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE focus_sessions SET ended_at_utc = $endedAt, end_reason = $reason WHERE id = $id AND ended_at_utc IS NULL;";
        command.Parameters.AddValue("$id", ToDb(sessionId));
        command.Parameters.AddValue("$endedAt", ToDb(endedAtUtc));
        command.Parameters.AddValue("$reason", (int)reason);
        return command.ExecuteNonQuery();
    });

    public bool HasSessionForOccurrence(Guid scheduleId, DateTimeOffset occurrenceStartUtc) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM focus_sessions WHERE schedule_id = $scheduleId AND occurrence_start_utc = $occurrence);";
        command.Parameters.AddValue("$scheduleId", ToDb(scheduleId));
        command.Parameters.AddValue("$occurrence", ToDb(occurrenceStartUtc));
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
    });
}
