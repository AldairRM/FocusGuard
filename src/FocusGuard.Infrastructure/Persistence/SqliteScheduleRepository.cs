using FocusGuard.Application.Persistence;
using FocusGuard.Domain.Schedules;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using static FocusGuard.Infrastructure.Persistence.SqliteMapping;

namespace FocusGuard.Infrastructure.Persistence;

public sealed class SqliteScheduleRepository(SqliteDatabase database, TimeProvider time, ILogger<SqliteScheduleRepository> logger) : IScheduleRepository
{
    private const string SelectSchedules = "SELECT id, profile_id, days, start_minute, end_minute, is_enabled FROM schedules";

    public IReadOnlyList<Schedule> GetAll() => SqliteDatabase.Run<IReadOnlyList<Schedule>>(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = SelectSchedules + " ORDER BY created_at_utc, rowid;";
        return Read(command);
    });

    public Schedule? Find(Guid scheduleId) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = SelectSchedules + " WHERE id = $id;";
        command.Parameters.AddValue("$id", ToDb(scheduleId));
        return Read(command).FirstOrDefault();
    });

    public void Add(Schedule schedule) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO schedules (id, profile_id, days, start_minute, end_minute, is_enabled, created_at_utc)
            VALUES ($id, $profileId, $days, $start, $end, $enabled, $now);
            """;
        AddParameters(command, schedule);
        command.Parameters.AddValue("$now", ToDb(time.GetUtcNow()));
        return command.ExecuteNonQuery();
    });

    public void Update(Schedule schedule) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE schedules
            SET days = $days, start_minute = $start, end_minute = $end, is_enabled = $enabled
            WHERE id = $id AND profile_id = $profileId;
            """;
        AddParameters(command, schedule);
        return command.ExecuteNonQuery();
    });

    public bool Delete(Guid scheduleId) => SqliteDatabase.Run(() =>
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM schedules WHERE id = $id;";
        command.Parameters.AddValue("$id", ToDb(scheduleId));
        return command.ExecuteNonQuery() > 0;
    });

    private static void AddParameters(SqliteCommand command, Schedule schedule)
    {
        command.Parameters.AddValue("$id", ToDb(schedule.Id));
        command.Parameters.AddValue("$profileId", ToDb(schedule.ProfileId));
        command.Parameters.AddValue("$days", (int)schedule.Days);
        command.Parameters.AddValue("$start", ToMinute(schedule.Start));
        command.Parameters.AddValue("$end", ToMinute(schedule.End));
        command.Parameters.AddValue("$enabled", schedule.IsEnabled ? 1 : 0);
    }

    private List<Schedule> Read(SqliteCommand command)
    {
        var schedules = new List<Schedule>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = ReadGuid(reader, 0);
            try
            {
                schedules.Add(new Schedule(
                    id,
                    ReadGuid(reader, 1),
                    (WeekDays)reader.GetInt64(2),
                    FromMinute(reader.GetInt64(3)),
                    FromMinute(reader.GetInt64(4)),
                    reader.GetInt64(5) != 0));
            }
            catch (ArgumentException ex)
            {
                logger.LogWarning(ex, "Rotina {ScheduleId} com dados inválidos foi ignorada.", id);
            }
        }

        return schedules;
    }

    private static int ToMinute(TimeOnly time) => (time.Hour * 60) + time.Minute;

    private static TimeOnly FromMinute(long minute) => minute is >= 0 and < 24 * 60
        ? new TimeOnly((int)(minute / 60), (int)(minute % 60))
        : throw new ArgumentOutOfRangeException(nameof(minute), minute, "Horário inválido.");
}
