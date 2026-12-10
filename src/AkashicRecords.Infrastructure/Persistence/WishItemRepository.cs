using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>Collections' « Envies » lists À lire / À jouer / À acheter (WishItem, see Domain/WishItem.cs). Same table on
/// the phone (data/Wishes.kt), synced; a removed wish goes to the Akashic bin (« Envie »).</summary>
public sealed class WishItemRepository
{
    private readonly SqliteConnectionFactory _factory;

    public WishItemRepository(SqliteConnectionFactory factory) => _factory = factory;

    private static string Now() => DateTime.Now.ToString("O");

    private const string Columns = "Id, List, Title, Kind, Priority, CoverImagePath, Note, CreatedAt, UpdatedAt";

    public int Add(WishItem item)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO WishItem (List, Title, Kind, Priority, CoverImagePath, Note, CreatedAt, UpdatedAt)
            VALUES ($list, $title, $kind, $priority, $cover, $note, $created, $created);
            SELECT last_insert_rowid();
            """;
        if (item.CreatedAt.Length == 0) item.CreatedAt = Now();
        item.UpdatedAt = item.CreatedAt;
        cmd.Parameters.AddWithValue("$list", item.List);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$kind", item.Kind);
        cmd.Parameters.AddWithValue("$priority", item.Priority);
        cmd.Parameters.AddWithValue("$cover", (object?)item.CoverImagePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$note", item.Note);
        cmd.Parameters.AddWithValue("$created", item.CreatedAt);
        item.Id = Convert.ToInt32((long)cmd.ExecuteScalar()!);
        return item.Id;
    }

    /// <summary>The wishes of every list in use (not in the bin).</summary>
    public IReadOnlyList<WishItem> GetAll() => Read("SELECT " + Columns + " FROM WishItem WHERE DeletedAt IS NULL");

    /// <summary>One list's wishes, the most wanted first, then by title (as « À voir »).</summary>
    public IReadOnlyList<WishItem> GetByList(string list) =>
        Read("SELECT " + Columns + " FROM WishItem WHERE List = $list AND DeletedAt IS NULL", ("$list", list))
            .OrderByDescending(w => w.Priority).ThenBy(w => w.Title, FrenchOrder.Comparer).ToList();

    public WishItem? GetById(int id) => Read("SELECT " + Columns + " FROM WishItem WHERE Id = $id AND DeletedAt IS NULL", ("$id", id)).FirstOrDefault();

    public void UpdatePriority(int id, int priority) => Exec("UPDATE WishItem SET Priority = $v, UpdatedAt = $now WHERE Id = $id", id, priority);

    public void UpdateCover(int id, string? cover) => Exec("UPDATE WishItem SET CoverImagePath = $v, UpdatedAt = $now WHERE Id = $id", id, cover);

    public void UpdateTitle(int id, string title) => Exec("UPDATE WishItem SET Title = $v, UpdatedAt = $now WHERE Id = $id", id, title);

    /// <summary>« Acheté ✓ » then « Oui, à lire »: the same wish moves to « À lire » (its kind, priority and picture kept).</summary>
    public void MoveToList(int id, string list) => Exec("UPDATE WishItem SET List = $v, UpdatedAt = $now WHERE Id = $id", id, list);

    /// <summary>To the Akashic bin (« Envie »); its picture stays until it is removed for good.</summary>
    public void Delete(int id) => new AkashicBin(_factory).Put("WishItem", id);

    /// <summary>« Lu ✓ » / « Joué ✓ »: the wish leaves its list for the ranked list <see cref="WishLists.DoneCategory"/>
    /// names, at <paramref name="tier"/>, with its picture (the same file: the work owns it now, which is why the row is
    /// removed outright and not put in the bin, whose purge would delete the picture). One transaction. Returns the new
    /// work's id, or null when the list files nothing (À acheter) or the wish is no longer there (already filed or removed
    /// on another device: never a second work). Same as « Vu ✓ » and the phone.</summary>
    public int? MoveToCollections(WishItem item, Tier tier)
    {
        if (WishLists.DoneCategory(item.List, item.Kind) is not { } category) return null;
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        // The row first: gone already, nothing is filed.
        using var delete = c.CreateCommand();
        delete.Transaction = tx;
        delete.CommandText = "DELETE FROM WishItem WHERE Id = $id AND DeletedAt IS NULL";
        delete.Parameters.AddWithValue("$id", item.Id);
        if (delete.ExecuteNonQuery() == 0) return null;
        using var insert = c.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO Artwork (Title, Category, Tier, CreatedAt, CoverImagePath, WatchPriority)
            VALUES ($title, $category, $tier, $createdAt, $cover, 0);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$title", item.Title);
        insert.Parameters.AddWithValue("$category", (int)category);
        insert.Parameters.AddWithValue("$tier", (int)tier);
        insert.Parameters.AddWithValue("$createdAt", DateTime.Now.ToString("O"));
        insert.Parameters.AddWithValue("$cover", (object?)item.CoverImagePath ?? DBNull.Value);
        var id = Convert.ToInt32((long)insert.ExecuteScalar()!);
        tx.Commit();
        return id;
    }

    private void Exec(string sql, int id, object? value)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$v", value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private List<WishItem> Read(string sql, params (string Name, object Value)[] args)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        var list = new List<WishItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new WishItem
            {
                Id = r.GetInt32(0), List = r.GetString(1), Title = r.GetString(2), Kind = r.GetString(3), Priority = r.GetInt32(4),
                CoverImagePath = r.IsDBNull(5) ? null : r.GetString(5), Note = r.GetString(6), CreatedAt = r.GetString(7), UpdatedAt = r.GetString(8),
            });
        return list;
    }
}
