using System.Globalization;
using DownloadManager.Core;
using Microsoft.Data.Sqlite;

namespace DownloadManager.Storage;

public sealed class SqliteDownloadRepository : IDownloadRepository
{
    private const string Columns =
        "id, url, file_name, file_name_locked, destination_directory, temp_path, status, total_bytes, " +
        "downloaded_bytes, accepts_ranges, etag, last_modified, error_message, created_at, completed_at, segment_count, queue_name, referrer, media_format, torrent_json";

    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SqliteDownloadRepository(string databasePath)
    {
        var full = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = full,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,      // lets files be deleted/moved as soon as the app closes them
            DefaultTimeout = 30,
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            await Migrator.MigrateAsync(conn, ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public async Task SaveAsync(DownloadItem item, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO downloads ({Columns})
                VALUES ($id, $url, $file_name, $locked, $dest, $temp, $status, $total, $done, $ranges,
                        $etag, $lastmod, $error, $created, $completed, $segments, $queue, $referrer, $media, $torrent)
                ON CONFLICT(id) DO UPDATE SET
                    url = excluded.url,
                    file_name = excluded.file_name,
                    file_name_locked = excluded.file_name_locked,
                    destination_directory = excluded.destination_directory,
                    temp_path = excluded.temp_path,
                    status = excluded.status,
                    total_bytes = excluded.total_bytes,
                    downloaded_bytes = excluded.downloaded_bytes,
                    accepts_ranges = excluded.accepts_ranges,
                    etag = excluded.etag,
                    last_modified = excluded.last_modified,
                    error_message = excluded.error_message,
                    created_at = excluded.created_at,
                    completed_at = excluded.completed_at,
                    segment_count = excluded.segment_count,
                    queue_name = excluded.queue_name,
                    referrer = excluded.referrer,
                    media_format = excluded.media_format,
                    torrent_json = excluded.torrent_json;
                """;
            Add(cmd, "$id", item.Id.ToString("D"));
            Add(cmd, "$url", item.Url);
            Add(cmd, "$file_name", item.FileName);
            Add(cmd, "$locked", item.FileNameLocked ? 1 : 0);
            Add(cmd, "$dest", item.DestinationDirectory);
            Add(cmd, "$temp", item.TempPath);
            Add(cmd, "$status", (int)item.Status);
            Add(cmd, "$total", item.TotalBytes);
            Add(cmd, "$done", item.DownloadedBytes);
            Add(cmd, "$ranges", item.AcceptsRanges ? 1 : 0);
            Add(cmd, "$etag", item.ETag);
            Add(cmd, "$lastmod", item.LastModified);
            Add(cmd, "$error", item.ErrorMessage);
            Add(cmd, "$created", item.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            Add(cmd, "$completed", item.CompletedAt?.ToString("O", CultureInfo.InvariantCulture));
            Add(cmd, "$segments", item.SegmentCount);
            Add(cmd, "$queue", item.QueueName);
            Add(cmd, "$referrer", item.Referrer);
            Add(cmd, "$media", item.MediaFormat);
            Add(cmd, "$torrent", item.Torrent?.Serialize());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public async Task<DownloadItem?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM downloads WHERE id = $id;";
        Add(cmd, "$id", id.ToString("D"));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<DownloadItem>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM downloads ORDER BY created_at;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        var items = new List<DownloadItem>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) items.Add(Map(reader));
        return items;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM downloads WHERE id = $id;";
            Add(cmd, "$id", id.ToString("D"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }


    // ---------------- queues ----------------

    public async Task<IReadOnlyList<QueueInfo>> ListQueuesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, max_concurrent, is_running, schedule_enabled, start_minutes, stop_minutes, days_mask FROM queues ORDER BY name;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        var queues = new List<QueueInfo>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            queues.Add(new QueueInfo
            {
                Name = reader.GetString(0),
                MaxConcurrent = reader.GetInt32(1),
                IsRunning = reader.GetInt64(2) != 0,
                ScheduleEnabled = reader.GetInt64(3) != 0,
                StartTime = TimeSpan.FromMinutes(reader.GetInt32(4)),
                StopTime = TimeSpan.FromMinutes(reader.GetInt32(5)),
                Days = reader.GetInt32(6),
            });
        }
        return queues;
    }

    public async Task SaveQueueAsync(QueueInfo queue, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO queues (name, max_concurrent, is_running, schedule_enabled, start_minutes, stop_minutes, days_mask)
                VALUES ($name, $max, $running, $sched, $start, $stop, $days)
                ON CONFLICT(name) DO UPDATE SET
                    max_concurrent = excluded.max_concurrent,
                    is_running = excluded.is_running,
                    schedule_enabled = excluded.schedule_enabled,
                    start_minutes = excluded.start_minutes,
                    stop_minutes = excluded.stop_minutes,
                    days_mask = excluded.days_mask;
                """;
            Add(cmd, "$name", queue.Name);
            Add(cmd, "$max", queue.MaxConcurrent);
            Add(cmd, "$running", queue.IsRunning ? 1 : 0);
            Add(cmd, "$sched", queue.ScheduleEnabled ? 1 : 0);
            Add(cmd, "$start", (int)queue.StartTime.TotalMinutes);
            Add(cmd, "$stop", (int)queue.StopTime.TotalMinutes);
            Add(cmd, "$days", queue.Days);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public async Task DeleteQueueAsync(string name, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM queues WHERE name = $name;";
            Add(cmd, "$name", name);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    // ---------------- settings ----------------

    public async Task<string?> GetSettingAsync(string key, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
        Add(cmd, "$key", key);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
            Add(cmd, "$key", key);
            Add(cmd, "$value", value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    // ------------------------------------------------------------------

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void Add(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string? NullableString(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static DateTimeOffset ParseDate(string s) =>
        DateTimeOffset.ParseExact(s, "O", CultureInfo.InvariantCulture);

    private static DownloadItem Map(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(0)),
        Url = r.GetString(1),
        FileName = r.GetString(2),
        FileNameLocked = r.GetInt64(3) != 0,
        DestinationDirectory = r.GetString(4),
        TempPath = r.GetString(5),
        Status = (DownloadStatus)r.GetInt32(6),
        TotalBytes = r.GetInt64(7),
        DownloadedBytes = r.GetInt64(8),
        AcceptsRanges = r.GetInt64(9) != 0,
        ETag = NullableString(r, 10),
        LastModified = NullableString(r, 11),
        ErrorMessage = NullableString(r, 12),
        CreatedAt = ParseDate(r.GetString(13)),
        CompletedAt = r.IsDBNull(14) ? null : ParseDate(r.GetString(14)),
        SegmentCount = r.GetInt32(15),
        QueueName = r.GetString(16),
        Referrer = NullableString(r, 17),
        MediaFormat = NullableString(r, 18),
        Torrent = DownloadManager.Core.Torrents.TorrentState.Deserialize(NullableString(r, 19)),
    };
}
