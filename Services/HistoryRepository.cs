using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PulseDesk.Models;

namespace PulseDesk.Services;

public sealed class HistoryRepository
{
    private readonly string _connectionString;
    private readonly int _retentionDays;
    private readonly object _writeGate = new();

    public string DatabasePath { get; }

    public HistoryRepository(string? databasePath = null, int retentionDays = 14)
    {
        _retentionDays = Math.Clamp(retentionDays, 1, 365);
        DatabasePath = databasePath ?? Path.Combine(AppSettings.DataDirectory, "pulsedesk.db");
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ToString();
    }

    public void Initialize()
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                cpu_load REAL NOT NULL,
                cpu_temp REAL NULL,
                gpu_load REAL NOT NULL,
                gpu_temp REAL NULL,
                gpu_power REAL NULL,
                gpu_fan_rpm REAL NULL,
                ram_load REAL NOT NULL,
                disk_active REAL NOT NULL,
                disk_read REAL NOT NULL,
                disk_write REAL NOT NULL,
                net_up REAL NOT NULL,
                net_down REAL NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_samples_ts ON samples(ts);
            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                severity TEXT NOT NULL,
                title TEXT NOT NULL,
                detail TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_events_ts ON events(ts);
            """;
        command.ExecuteNonQuery();
        Cleanup();
    }

    public void InsertSample(DateTime timestamp, MetricSnapshot snapshot)
    {
        lock (_writeGate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO samples
                    (ts, cpu_load, cpu_temp, gpu_load, gpu_temp, gpu_power, gpu_fan_rpm, ram_load,
                     disk_active, disk_read, disk_write, net_up, net_down)
                VALUES
                    ($ts, $cpu_load, $cpu_temp, $gpu_load, $gpu_temp, $gpu_power, $gpu_fan_rpm, $ram_load,
                     $disk_active, $disk_read, $disk_write, $net_up, $net_down);
                """;
            command.Parameters.AddWithValue("$ts", new DateTimeOffset(timestamp).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$cpu_load", snapshot.CpuLoad);
            command.Parameters.AddWithValue("$cpu_temp", (object?)snapshot.CpuTemperature ?? DBNull.Value);
            command.Parameters.AddWithValue("$gpu_load", snapshot.GpuLoad);
            command.Parameters.AddWithValue("$gpu_temp", (object?)snapshot.GpuTemperature ?? DBNull.Value);
            command.Parameters.AddWithValue("$gpu_power", (object?)snapshot.GpuPower ?? DBNull.Value);
            command.Parameters.AddWithValue("$gpu_fan_rpm", (object?)snapshot.GpuFanRpm ?? DBNull.Value);
            command.Parameters.AddWithValue("$ram_load", snapshot.RamLoad);
            command.Parameters.AddWithValue("$disk_active", snapshot.DiskActivePercent);
            command.Parameters.AddWithValue("$disk_read", snapshot.DiskReadMBs);
            command.Parameters.AddWithValue("$disk_write", snapshot.DiskWriteMBs);
            command.Parameters.AddWithValue("$net_up", snapshot.NetworkUpKBps);
            command.Parameters.AddWithValue("$net_down", snapshot.NetworkDownKBps);
            command.ExecuteNonQuery();
        }
    }

    public AlertEvent InsertEvent(AlertEvent alert)
    {
        lock (_writeGate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO events (ts, severity, title, detail)
                VALUES ($ts, $severity, $title, $detail);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$ts", new DateTimeOffset(alert.Time).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$severity", alert.Severity);
            command.Parameters.AddWithValue("$title", alert.Title);
            command.Parameters.AddWithValue("$detail", alert.Detail);
            var id = Convert.ToInt64(command.ExecuteScalar() ?? 0L);
            return new AlertEvent
            {
                Id = id,
                Time = alert.Time,
                Severity = alert.Severity,
                Title = alert.Title,
                Detail = alert.Detail
            };
        }
    }

    public IReadOnlyList<AlertEvent> LoadRecentEvents(int limit = 250)
    {
        var rows = new List<AlertEvent>();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, ts, severity, title, detail
            FROM events
            ORDER BY ts DESC, id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new AlertEvent
            {
                Id = reader.GetInt64(0),
                Time = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)).LocalDateTime,
                Severity = reader.GetString(2),
                Title = reader.GetString(3),
                Detail = reader.GetString(4)
            });
        }
        return rows;
    }

    public void DeleteAllEvents()
    {
        lock (_writeGate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM events;";
            command.ExecuteNonQuery();
        }
    }

    public void CleanupExpired()
    {
        lock (_writeGate)
            Cleanup();
    }

    public int ExportSamplesCsv(string path)
    {
        var count = 0;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ts, cpu_load, cpu_temp, gpu_load, gpu_temp, gpu_power, gpu_fan_rpm, ram_load,
                   disk_active, disk_read, disk_write, net_up, net_down
            FROM samples
            WHERE ts >= $cutoff
            ORDER BY ts ASC;
            """;
        command.Parameters.AddWithValue("$cutoff", DateTimeOffset.UtcNow.AddDays(-_retentionDays).ToUnixTimeMilliseconds());
        using var reader = command.ExecuteReader();
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("time,cpu_load_percent,cpu_temp_c,gpu_load_percent,gpu_temp_c,gpu_power_w,gpu_fan_rpm,ram_load_percent,disk_active_percent,disk_read_mb_s,disk_write_mb_s,net_up_kb_s,net_down_kb_s");
        while (reader.Read())
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)).LocalDateTime
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var values = new List<string> { time };
            for (var i = 1; i < reader.FieldCount; i++)
            {
                if (reader.IsDBNull(i))
                    values.Add(string.Empty);
                else
                    values.Add(reader.GetDouble(i).ToString("0.###", CultureInfo.InvariantCulture));
            }
            writer.WriteLine(string.Join(",", values));
            count++;
        }
        return count;
    }

    public int ExportEventsCsv(string path)
    {
        var count = 0;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ts, severity, title, detail FROM events ORDER BY ts ASC;";
        using var reader = command.ExecuteReader();
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("time,severity,title,detail");
        while (reader.Read())
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)).LocalDateTime
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            writer.WriteLine(string.Join(",", new[]
            {
                time,
                Csv(reader.GetString(1)),
                Csv(reader.GetString(2)),
                Csv(reader.GetString(3))
            }));
            count++;
        }
        return count;
    }

    public long CountSamples()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM samples;";
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Cleanup()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-_retentionDays).ToUnixTimeMilliseconds();
        command.CommandText = """
            DELETE FROM samples WHERE ts < $cutoff;
            DELETE FROM events WHERE ts < $cutoff;
            """;
        command.Parameters.AddWithValue("$cutoff", cutoff);
        command.ExecuteNonQuery();
    }

    private static string Csv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}
