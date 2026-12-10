using Microsoft.Data.Sqlite;

namespace AkashicRecords.Hub;

/// <summary>
/// The journal's id (GUIDE-REPRISE.md §6). A database put back from a backup starts its `sync_log` again from the
/// backup's last `seq`: the numbers after it are handed out a second time, to other rows, while the devices have
/// already read past them. "The hub is behind me" (head_seq lower than a device's cursor) only lasts until some
/// device sends something; after that a device would carry on, skipping rows and never sending back what the backup
/// missed. So the journal carries a random id, given at creation and renewed by every restore (restore.sh, or the
/// `new-journal` command for a restore done by hand). Every pull answers with it; a device that sees it change
/// starts over with this hub (SyncEngine.ResetForHub: everything sent again, merged, nothing deleted).
/// </summary>
public sealed partial class HubStore
{
    private static void EnsureJournalId(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS hub_meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            INSERT OR IGNORE INTO hub_meta(key, value) VALUES ('journal_id', $id);
            """;
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        cmd.ExecuteNonQuery();
    }

    private static string? ReadJournalId(SqliteConnection c, SqliteTransaction? tx)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM hub_meta WHERE key = 'journal_id'";
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// The last `seq` the backup held when it was put back (`journal_base`, written with the new id), null when unknown
    /// (never restored, or restored by an older restore.sh). A row at or below it is the backup's: older than what the
    /// devices last synchronised, so a device starting over sends its own version on top instead of merging it in. A
    /// row above it was written after the restore and is merged as usual (SyncEngine.ResetState).
    /// </summary>
    private static long? ReadJournalBase(SqliteConnection c, SqliteTransaction? tx)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM hub_meta WHERE key = 'journal_base'";
        return cmd.ExecuteScalar() is string s && long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>The id of this journal (see the class comment).</summary>
    public string JournalId()
    {
        using var c = Open();
        return ReadJournalId(c, null) ?? "";
    }

    /// <summary>
    /// Gives the journal a new id: what a restore does, on the database file put back, while the hub is stopped.
    /// Every device then starts over with it at its next sync. Returns the new id.
    /// </summary>
    public static string NewJournal(string dbPath)
    {
        var id = Guid.NewGuid().ToString("N");
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS hub_meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            INSERT INTO hub_meta(key, value) VALUES ('journal_id', $id) ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        // Where the backup's journal ends (ReadJournalBase): what comes after it is new.
        using var hasLog = c.CreateCommand();
        hasLog.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sync_log'";
        if ((long)hasLog.ExecuteScalar()! > 0)
        {
            using var b = c.CreateCommand();
            b.CommandText = """
                INSERT INTO hub_meta(key, value) SELECT 'journal_base', CAST(COALESCE(MAX(seq), 0) AS TEXT) FROM sync_log WHERE true
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            b.ExecuteNonQuery();
        }
        return id;
    }
}
