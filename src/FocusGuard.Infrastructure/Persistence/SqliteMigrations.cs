namespace FocusGuard.Infrastructure.Persistence;

/// <summary>
/// Migrações versionadas, aplicadas em ordem dentro de transações. A versão aplicada fica em
/// <c>PRAGMA user_version</c>. Nunca altere uma migração publicada: acrescente uma nova.
/// </summary>
internal static class SqliteMigrations
{
    public static IReadOnlyList<Migration> All { get; } =
    [
        new(1, "Perfis, regras de programas e sessões", """
            CREATE TABLE profiles (
                id              TEXT    NOT NULL PRIMARY KEY,
                name            TEXT    NOT NULL COLLATE NOCASE UNIQUE,
                unlock_level    INTEGER NOT NULL DEFAULT 0,
                password_hash   TEXT    NULL,
                sort_order      INTEGER NOT NULL DEFAULT 0,
                created_at_utc  INTEGER NOT NULL
            );

            CREATE TABLE application_rules (
                id                    TEXT    NOT NULL PRIMARY KEY,
                profile_id            TEXT    NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                executable_path       TEXT    NOT NULL,
                display_name          TEXT    NOT NULL,
                source_shortcut_path  TEXT    NULL,
                created_at_utc        INTEGER NOT NULL
            );

            CREATE UNIQUE INDEX ux_application_rules_profile_path
                ON application_rules (profile_id, executable_path COLLATE NOCASE);

            -- Snapshot da sessão: perfil, política de desbloqueio e regras no momento do início.
            CREATE TABLE focus_sessions (
                id              TEXT    NOT NULL PRIMARY KEY,
                profile_id      TEXT    NULL REFERENCES profiles(id) ON DELETE SET NULL,
                profile_name    TEXT    NOT NULL,
                kind            INTEGER NOT NULL DEFAULT 0, -- 0 = temporizador
                started_at_utc  INTEGER NOT NULL,
                ends_at_utc     INTEGER NOT NULL,
                unlock_level    INTEGER NOT NULL,
                password_hash   TEXT    NULL,
                ended_at_utc    INTEGER NULL,
                end_reason      INTEGER NULL
            );

            CREATE INDEX ix_focus_sessions_unfinished ON focus_sessions (ended_at_utc) WHERE ended_at_utc IS NULL;

            CREATE TABLE session_application_rules (
                session_id            TEXT NOT NULL REFERENCES focus_sessions(id) ON DELETE CASCADE,
                rule_id               TEXT NOT NULL,
                executable_path       TEXT NOT NULL,
                display_name          TEXT NOT NULL,
                source_shortcut_path  TEXT NULL,
                PRIMARY KEY (session_id, rule_id)
            );

            INSERT INTO profiles (id, name, unlock_level, sort_order, created_at_utc) VALUES
                ('6f1c2a4e-0b8d-4c55-9a51-3d2e7f9b1a01', 'Trabalho', 0, 1, CAST(strftime('%s', 'now') AS INTEGER) * 1000),
                ('6f1c2a4e-0b8d-4c55-9a51-3d2e7f9b1a02', 'Estudos', 0, 2, CAST(strftime('%s', 'now') AS INTEGER) * 1000),
                ('6f1c2a4e-0b8d-4c55-9a51-3d2e7f9b1a03', 'Hora de dormir', 0, 3, CAST(strftime('%s', 'now') AS INTEGER) * 1000);
            """),

        new(2, "Rotinas semanais", """
            -- Dias como bitmask (bit = DayOfWeek, domingo = 0); horários locais em minutos desde 00:00.
            CREATE TABLE schedules (
                id              TEXT    NOT NULL PRIMARY KEY,
                profile_id      TEXT    NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                days            INTEGER NOT NULL,
                start_minute    INTEGER NOT NULL CHECK (start_minute BETWEEN 0 AND 1439),
                end_minute      INTEGER NOT NULL CHECK (end_minute BETWEEN 0 AND 1439),
                is_enabled      INTEGER NOT NULL DEFAULT 1,
                created_at_utc  INTEGER NOT NULL
            );

            CREATE INDEX ix_schedules_profile ON schedules (profile_id);

            -- Sessões de rotina (kind = 1): rotina e início da ocorrência. Sem chave estrangeira para
            -- preservar o histórico se a rotina for excluída.
            ALTER TABLE focus_sessions ADD COLUMN schedule_id TEXT NULL;
            ALTER TABLE focus_sessions ADD COLUMN occurrence_start_utc INTEGER NULL;

            CREATE INDEX ix_focus_sessions_occurrence
                ON focus_sessions (schedule_id, occurrence_start_utc) WHERE schedule_id IS NOT NULL;
            """),

        new(3, "Regras de sites", """
            -- host normalizado (minúsculas, ASCII, sem www.); path vazio = site inteiro.
            CREATE TABLE website_rules (
                id                  TEXT    NOT NULL PRIMARY KEY,
                profile_id          TEXT    NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                host                TEXT    NOT NULL,
                include_subdomains  INTEGER NOT NULL,
                path                TEXT    NOT NULL DEFAULT '',
                is_exception        INTEGER NOT NULL,
                created_at_utc      INTEGER NOT NULL
            );

            CREATE UNIQUE INDEX ux_website_rules_target
                ON website_rules (profile_id, host, include_subdomains, path, is_exception);

            CREATE TABLE session_website_rules (
                session_id          TEXT    NOT NULL REFERENCES focus_sessions(id) ON DELETE CASCADE,
                rule_id             TEXT    NOT NULL,
                host                TEXT    NOT NULL,
                include_subdomains  INTEGER NOT NULL,
                path                TEXT    NOT NULL,
                is_exception        INTEGER NOT NULL,
                PRIMARY KEY (session_id, rule_id)
            );
            """),
    ];

    public static int LatestVersion => All[^1].Version;

    internal sealed record Migration(int Version, string Description, string Sql);
}
