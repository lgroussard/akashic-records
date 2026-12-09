using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Hub;

/// <summary>A device's saved settings, without their content: what « Reprendre les réglages de… » lists.</summary>
public sealed record DeviceSettingsInfo(string DeviceId, string Name, string Kind, string SavedAt, bool Revoked);

// Each device's own settings (PC config.json, phone preferences), so a reinstalled device can take them back
// (GUIDE-REPRISE risk 10). One row per device, replaced on every save; never merged between devices. A revoked
// device keeps its row: that is precisely the one a fresh install wants back. It lives in hub.db, so the nightly
// backup carries it.
public sealed partial class HubStore
{
    public const int MaxSettingsBytes = 256 * 1024;

    private void EnsureSettingsTable(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS device_settings(
                device_id TEXT PRIMARY KEY,
                kind      TEXT NOT NULL,
                settings  TEXT NOT NULL,
                saved_at  TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void SaveSettings(string deviceId, string kind, string json)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO device_settings(device_id, kind, settings, saved_at) VALUES ($id, $kind, $json, $at)
                ON CONFLICT(device_id) DO UPDATE SET kind = excluded.kind, settings = excluded.settings, saved_at = excluded.saved_at
                """;
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Every saved settings row with its device's name, newest first.</summary>
    public List<DeviceSettingsInfo> SettingsList()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT s.device_id, COALESCE(d.name, s.device_id), s.kind, s.saved_at, COALESCE(d.revoked, 1)
            FROM device_settings s LEFT JOIN devices d ON d.device_id = s.device_id
            ORDER BY s.saved_at DESC
            """;
        using var r = cmd.ExecuteReader();
        var list = new List<DeviceSettingsInfo>();
        while (r.Read()) list.Add(new DeviceSettingsInfo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4) != 0));
        return list;
    }

    /// <summary>(kind, saved_at, settings JSON) of one device, or null.</summary>
    public (string Kind, string SavedAt, string Json)? Settings(string deviceId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT kind, saved_at, settings FROM device_settings WHERE device_id = $id";
        cmd.Parameters.AddWithValue("$id", deviceId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetString(1), r.GetString(2)) : null;
    }

    public static bool IsSettingsKind(string? kind) => kind is "pc" or "phone";
}
