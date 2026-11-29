using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

// Central place to open connections to the app's SQLite db, stored next to the exe
// (<exe folder>\data\akashic.db) so the whole app folder stays portable. In a profile slot: the slot's keyed
// database (see AppPaths, KeyedSqlite).
public sealed class SqliteConnectionFactory
{
    private readonly string _connectionString;
    private readonly string? _keyHex;

    public SqliteConnectionFactory()
    {
        if (AppPaths.Slot is { } slot)
        {
            _keyHex = slot.DbKeyHex;
            _connectionString = KeyedSqlite.ConnectionString(AppPaths.DatabasePath);
            return;
        }
        var folder = Path.Combine(AppPaths.Base, "data");
        Directory.CreateDirectory(folder);
        var dbPath = Path.Combine(folder, "akashic.db");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
    }

    public SqliteConnection CreateOpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        if (_keyHex is not null)
        {
            try { KeyedSqlite.ApplyKey(connection, _keyHex); }
            catch { connection.Dispose(); throw; }
        }
        return connection;
    }
}
