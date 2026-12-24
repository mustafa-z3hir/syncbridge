using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SyncBridge.Host;

public sealed record DeviceRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Manufacturer { get; init; }
    public required string Model { get; init; }
    public required string Android { get; init; }
    public required int Sdk { get; init; }
    public string AppVersion { get; init; } = "";
    public required string KeyHash { get; init; }
    public required long Created { get; init; }
    public required long LastSeen { get; init; }
    public string LastAddress { get; init; } = "";
    public bool Revoked { get; init; }
}

public sealed record HostSettings
{
    public required string PcId { get; init; }
    public required string PcName { get; init; }
    public int HttpPort { get; init; } = 47800;
    public int WssPort { get; init; } = 47801;
    public string ExtraAddress { get; init; } = "";
    public string ApkPath { get; init; } = "";
    public bool MinimizeToTray { get; init; } = true;
}

/// <summary>
/// SQLite persistence for paired devices and host settings.
/// </summary>
public sealed class DeviceRepository
{
    private readonly string _connectionString;
    private readonly Lock _dbLock = new();

    public DeviceRepository(string? dbPath = null)
    {
        var path = string.IsNullOrWhiteSpace(dbPath)
            ? Path.Combine(CertificateStore.GetDefaultDataDirectory(), "syncbridge.db")
            : dbPath;

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS devices (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    manufacturer TEXT NOT NULL,
                    model TEXT NOT NULL,
                    android TEXT NOT NULL,
                    sdk INTEGER NOT NULL,
                    app_version TEXT NOT NULL DEFAULT '',
                    key_hash TEXT NOT NULL,
                    created INTEGER NOT NULL,
                    last_seen INTEGER NOT NULL,
                    last_address TEXT NOT NULL DEFAULT '',
                    revoked INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public HostSettings GetOrCreateSettings()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            var map = ReadSettingsMap(conn);

            var changed = false;
            if (!map.TryGetValue("pcId", out var pcId) || string.IsNullOrWhiteSpace(pcId))
            {
                pcId = Guid.NewGuid().ToString("D");
                SetSetting(conn, "pcId", pcId);
                changed = true;
            }

            if (!map.TryGetValue("pcName", out var pcName) || string.IsNullOrWhiteSpace(pcName))
            {
                pcName = Environment.MachineName;
                SetSetting(conn, "pcName", pcName);
                changed = true;
            }

            _ = changed;

            return new HostSettings
            {
                PcId = pcId,
                PcName = pcName,
                HttpPort = map.TryGetValue("httpPort", out var hp) && int.TryParse(hp, out var httpPort) ? httpPort : 47800,
                WssPort = map.TryGetValue("wssPort", out var wp) && int.TryParse(wp, out var wssPort) ? wssPort : 47801,
                ExtraAddress = map.GetValueOrDefault("extraAddress", ""),
                ApkPath = map.GetValueOrDefault("apkPath", ""),
                MinimizeToTray = !map.TryGetValue("minimizeToTray", out var mtt) || !bool.TryParse(mtt, out var b) || b
            };
        }
    }

    public void SaveSettings(HostSettings settings)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            SetSetting(conn, "pcId", settings.PcId, tx);
            SetSetting(conn, "pcName", settings.PcName, tx);
            SetSetting(conn, "httpPort", settings.HttpPort.ToString(), tx);
            SetSetting(conn, "wssPort", settings.WssPort.ToString(), tx);
            SetSetting(conn, "extraAddress", settings.ExtraAddress ?? "", tx);
            SetSetting(conn, "apkPath", settings.ApkPath ?? "", tx);
            SetSetting(conn, "minimizeToTray", settings.MinimizeToTray.ToString(), tx);
            tx.Commit();
        }
    }

    private static Dictionary<string, string> ReadSettingsMap(SqliteConnection conn)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetString(1);
        }
        return map;
    }

    private static void SetSetting(SqliteConnection conn, string key, string value, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    public void UpsertDevice(DeviceRecord device)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO devices (id, name, manufacturer, model, android, sdk, app_version, key_hash, created, last_seen, last_address, revoked)
                VALUES ($id, $name, $manufacturer, $model, $android, $sdk, $app_version, $key_hash, $created, $last_seen, $last_address, $revoked)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    manufacturer = excluded.manufacturer,
                    model = excluded.model,
                    android = excluded.android,
                    sdk = excluded.sdk,
                    app_version = excluded.app_version,
                    key_hash = excluded.key_hash,
                    last_seen = excluded.last_seen,
                    last_address = excluded.last_address,
                    revoked = excluded.revoked;
                """;
            cmd.Parameters.AddWithValue("$id", device.Id);
            cmd.Parameters.AddWithValue("$name", device.Name);
            cmd.Parameters.AddWithValue("$manufacturer", device.Manufacturer);
            cmd.Parameters.AddWithValue("$model", device.Model);
            cmd.Parameters.AddWithValue("$android", device.Android);
            cmd.Parameters.AddWithValue("$sdk", device.Sdk);
            cmd.Parameters.AddWithValue("$app_version", device.AppVersion);
            cmd.Parameters.AddWithValue("$key_hash", device.KeyHash);
            cmd.Parameters.AddWithValue("$created", device.Created);
            cmd.Parameters.AddWithValue("$last_seen", device.LastSeen);
            cmd.Parameters.AddWithValue("$last_address", device.LastAddress);
            cmd.Parameters.AddWithValue("$revoked", device.Revoked ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    public DeviceRecord? GetDevice(string id)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, manufacturer, model, android, sdk, app_version, key_hash, created, last_seen, last_address, revoked
                FROM devices WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadDevice(reader) : null;
        }
    }

    public IReadOnlyList<DeviceRecord> ListDevices(bool includeRevoked = false)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = includeRevoked
                ? "SELECT id, name, manufacturer, model, android, sdk, app_version, key_hash, created, last_seen, last_address, revoked FROM devices ORDER BY last_seen DESC;"
                : "SELECT id, name, manufacturer, model, android, sdk, app_version, key_hash, created, last_seen, last_address, revoked FROM devices WHERE revoked = 0 ORDER BY last_seen DESC;";
            using var reader = cmd.ExecuteReader();
            var list = new List<DeviceRecord>();
            while (reader.Read())
            {
                list.Add(ReadDevice(reader));
            }
            return list;
        }
    }

    public void UpdateLastSeen(string id, long lastSeen, string? lastAddress = null, string? name = null, string? android = null, int? sdk = null, string? appVersion = null)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE devices
                SET last_seen = $last_seen,
                    last_address = COALESCE($last_address, last_address),
                    name = COALESCE($name, name),
                    android = COALESCE($android, android),
                    sdk = COALESCE($sdk, sdk),
                    app_version = COALESCE($app_version, app_version)
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$last_seen", lastSeen);
            cmd.Parameters.AddWithValue("$last_address", (object?)lastAddress ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$android", (object?)android ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sdk", (object?)sdk ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$app_version", (object?)appVersion ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public void RevokeDevice(string id)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE devices SET revoked = 1, key_hash = '' WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteDevice(string id)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM devices WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public static string HashDeviceKey(string deviceKeyBase64)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(deviceKeyBase64));
        return Convert.ToHexStringLower(bytes);
    }

    public static bool VerifyDeviceKey(string deviceKeyBase64, string storedHashHex)
    {
        if (string.IsNullOrEmpty(deviceKeyBase64) || string.IsNullOrEmpty(storedHashHex))
            return false;

        var computed = Encoding.ASCII.GetBytes(HashDeviceKey(deviceKeyBase64));
        var expected = Encoding.ASCII.GetBytes(storedHashHex);
        return computed.Length == expected.Length &&
               CryptographicOperations.FixedTimeEquals(computed, expected);
    }

    private static DeviceRecord ReadDevice(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Manufacturer = r.GetString(2),
        Model = r.GetString(3),
        Android = r.GetString(4),
        Sdk = r.GetInt32(5),
        AppVersion = r.GetString(6),
        KeyHash = r.GetString(7),
        Created = r.GetInt64(8),
        LastSeen = r.GetInt64(9),
        LastAddress = r.GetString(10),
        Revoked = r.GetInt32(11) != 0
    };
}
