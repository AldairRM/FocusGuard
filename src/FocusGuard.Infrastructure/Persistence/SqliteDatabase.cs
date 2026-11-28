using System.Globalization;
using FocusGuard.Application.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Persistence;

/// <summary>
/// Arquivo SQLite local. Cada operação abre uma conexão (com pooling), com chaves estrangeiras
/// ligadas e WAL para leituras concorrentes com o motor.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteDatabase> _logger;

    public SqliteDatabase(string databasePath, ILogger<SqliteDatabase> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        _logger = logger;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 5,
        }.ToString();
    }

    public string DatabasePath { get; }

    /// <summary>Cria o arquivo se necessário, aplica migrações pendentes e verifica a integridade.</summary>
    public void Initialize() => Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);

        using var connection = Open();
        Execute(connection, "PRAGMA journal_mode = WAL;");

        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (version > SqliteMigrations.LatestVersion)
        {
            throw new StorageException(
                $"O banco de dados foi criado por uma versão mais nova do FocusGuard (esquema {version}).");
        }

        foreach (var migration in SqliteMigrations.All.Where(m => m.Version > version))
        {
            using var transaction = connection.BeginTransaction();
            Execute(connection, migration.Sql, transaction);
            Execute(connection, string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {migration.Version};"), transaction);
            transaction.Commit();
            _logger.LogInformation("Migração {Version} aplicada: {Description}.", migration.Version, migration.Description);
        }

        var integrity = Scalar(connection, "PRAGMA quick_check;") as string;
        if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new StorageException($"O banco de dados está corrompido ({integrity}).");
        }

        return 0;
    });

    public int GetSchemaVersion() => Run(() =>
    {
        using var connection = Open();
        return Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
    });

    /// <summary>
    /// Recuperação: move o arquivo (e os arquivos WAL) para um backup com data e hora, para que um
    /// banco novo seja criado. Nada é apagado. Retorna o caminho do backup.
    /// </summary>
    public string MoveToBackup(DateTimeOffset now)
    {
        SqliteConnection.ClearAllPools();
        var backup = string.Create(CultureInfo.InvariantCulture, $"{DatabasePath}.corrompido-{now:yyyyMMdd-HHmmss}");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            if (File.Exists(DatabasePath + suffix))
            {
                File.Move(DatabasePath + suffix, backup + suffix);
            }
        }

        _logger.LogWarning("Banco de dados movido para {Backup}.", backup);
        return backup;
    }

    internal SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA foreign_keys = ON;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Executa uma operação convertendo falhas do SQLite em <see cref="StorageException"/>.</summary>
    internal static T Run<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (SqliteException ex)
        {
            throw new StorageException($"Erro no banco de dados local: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageException($"Não foi possível acessar o banco de dados local: {ex.Message}", ex);
        }
    }

    internal static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
