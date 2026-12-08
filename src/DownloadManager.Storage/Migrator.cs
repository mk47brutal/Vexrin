using Microsoft.Data.Sqlite;

namespace DownloadManager.Storage;

/// <summary>Forward-only schema migrations tracked with PRAGMA user_version.</summary>
internal static class Migrator
{
    private const string V1 = """
        CREATE TABLE downloads (
            id                    TEXT    NOT NULL PRIMARY KEY,
            url                   TEXT    NOT NULL,
            file_name             TEXT    NOT NULL,
            file_name_locked      INTEGER NOT NULL DEFAULT 0,
            destination_directory TEXT    NOT NULL,
            temp_path             TEXT    NOT NULL,
            status                INTEGER NOT NULL,
            total_bytes           INTEGER NOT NULL DEFAULT -1,
            downloaded_bytes      INTEGER NOT NULL DEFAULT 0,
            accepts_ranges        INTEGER NOT NULL DEFAULT 0,
            etag                  TEXT,
            last_modified         TEXT,
            error_message         TEXT,
            created_at            TEXT    NOT NULL,
            completed_at          TEXT
        );
        CREATE INDEX ix_downloads_status ON downloads(status);
        """;

    private const string V2 = """
        ALTER TABLE downloads ADD COLUMN segment_count INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE downloads ADD COLUMN queue_name    TEXT    NOT NULL DEFAULT 'Main';

        CREATE TABLE queues (
            name             TEXT    NOT NULL PRIMARY KEY COLLATE NOCASE,
            max_concurrent   INTEGER NOT NULL DEFAULT 3,
            is_running       INTEGER NOT NULL DEFAULT 1,
            schedule_enabled INTEGER NOT NULL DEFAULT 0,
            start_minutes    INTEGER NOT NULL DEFAULT 120,
            stop_minutes     INTEGER NOT NULL DEFAULT 360,
            days_mask        INTEGER NOT NULL DEFAULT 127
        );

        CREATE TABLE settings (
            key   TEXT NOT NULL PRIMARY KEY,
            value TEXT NOT NULL
        );
        """;

    private const string V3 = """
        ALTER TABLE downloads ADD COLUMN referrer TEXT;
        """;

    private const string V4 = """
        ALTER TABLE downloads ADD COLUMN media_format TEXT;
        """;

    private const string V5 = """
        ALTER TABLE downloads ADD COLUMN torrent_json TEXT;
        """;

    // Append new (version, sql) entries here; never edit shipped ones.
    private static readonly (int Version, string Sql)[] Migrations = [(1, V1), (2, V2), (3, V3), (4, V4), (5, V5)];

    public static async Task MigrateAsync(SqliteConnection conn, CancellationToken ct)
    {
        await ExecuteAsync(conn, null, "PRAGMA journal_mode = WAL;", ct);

        int current;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version;";
            current = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }

        foreach (var (version, sql) in Migrations.Where(m => m.Version > current).OrderBy(m => m.Version))
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            await ExecuteAsync(conn, tx, sql, ct);
            await ExecuteAsync(conn, tx, $"PRAGMA user_version = {version};", ct);
            await tx.CommitAsync(ct);
        }
    }

    private static async Task ExecuteAsync(SqliteConnection conn, SqliteTransaction? tx, string sql, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
