using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// The keyed database of a profile slot: SQLCipher 4 with its default settings, opened with a raw 32-byte key
/// (<c>PRAGMA key = "x'&lt;64 hex&gt;'"</c> right after open: no passphrase KDF on top of ProfileSlotKey's).
/// Default mode never calls this: Microsoft.Data.Sqlite stays on its bundled e_sqlite3.
/// </summary>
public static class KeyedSqlite
{
    /// <summary>
    /// Switches the process to the SQLCipher engine. Must run before any connection is opened: Microsoft.Data.Sqlite's
    /// own initialisation (which selects e_sqlite3) is forced first, then replaced.
    /// </summary>
    public static void UseKeyedProvider()
    {
        new SqliteConnection().Dispose();
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlcipher());
    }

    /// <summary>No pooling: every connection is opened and keyed afresh.</summary>
    public static string ConnectionString(string dbPath) =>
        new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();

    /// <summary>Gives an open connection its key; to be called before any other statement.</summary>
    public static void ApplyKey(SqliteConnection connection, string keyHex)
    {
        if (keyHex.Length != 64 || !keyHex.All(Uri.IsHexDigit)) throw new ArgumentException("bad key", nameof(keyHex));
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA key = \"x'{keyHex}'\";";
        command.ExecuteNonQuery();
    }

    public static SqliteConnection Open(string dbPath, string keyHex)
    {
        var connection = new SqliteConnection(ConnectionString(dbPath));
        connection.Open();
        try { ApplyKey(connection, keyHex); }
        catch { connection.Dispose(); throw; }
        return connection;
    }
}
