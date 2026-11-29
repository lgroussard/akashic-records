using Microsoft.Data.Sqlite;

namespace AkashicRecords.Sync;

/// <summary>
/// How this library opens the local database. By default as it always did. When the app runs on a keyed database
/// (SQLCipher engine selected by the app, raw key set here), every connection gets the key right after opening.
/// </summary>
public static class SyncDatabase
{
    /// <summary>64 hex digits of the raw database key, or null for a plain database.</summary>
    public static string? RawKeyHex { get; set; }

    internal static string ConnectionString(string dbPath) => RawKeyHex is null
        ? new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()
        : new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();

    internal static SqliteConnection Open(string connectionString)
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        if (RawKeyHex is { } key)
        {
            try
            {
                using var command = db.CreateCommand();
                command.CommandText = $"PRAGMA key = \"x'{key}'\";";
                command.ExecuteNonQuery();
            }
            catch { db.Dispose(); throw; }
        }
        return db;
    }
}
