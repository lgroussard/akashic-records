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
        return id;
    }
}
