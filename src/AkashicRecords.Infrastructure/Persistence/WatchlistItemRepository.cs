using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class WatchlistItemRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public WatchlistItemRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(WatchlistItem item)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO WatchlistItem (Title, Category, Priority, CoverImagePath, AddedAt)
            VALUES ($title, $category, $priority, $coverImagePath, $addedAt);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$title", item.Title);
        command.Parameters.AddWithValue("$category", (int)item.Category);
        command.Parameters.AddWithValue("$priority", (int)item.Priority);
        command.Parameters.AddWithValue("$coverImagePath", (object?)item.CoverImagePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$addedAt", item.AddedAt.ToString("O"));
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public IReadOnlyList<WatchlistItem> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Title, Category, Priority, CoverImagePath, AddedAt FROM WatchlistItem WHERE DeletedAt IS NULL ORDER BY Priority DESC, Title;";
        return ReadAll(command).OrderByDescending(w => w.Priority).ThenBy(w => w.Title, FrenchOrder.Comparer).ToList();
    }

    public IReadOnlyList<WatchlistItem> GetByCategory(WatchlistCategory category)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Title, Category, Priority, CoverImagePath, AddedAt FROM WatchlistItem WHERE Category = $category AND DeletedAt IS NULL ORDER BY Priority DESC, Title;";
        command.Parameters.AddWithValue("$category", (int)category);
        return ReadAll(command).OrderByDescending(w => w.Priority).ThenBy(w => w.Title, FrenchOrder.Comparer).ToList();
    }

    public void UpdateTitle(int id, string title)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE WatchlistItem SET Title = $title WHERE Id = $id;";
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void UpdatePriority(int id, WatchPriority priority)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE WatchlistItem SET Priority = $priority WHERE Id = $id;";
        command.Parameters.AddWithValue("$priority", (int)priority);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void UpdateCover(int id, string? coverPath)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE WatchlistItem SET CoverImagePath = $coverImagePath WHERE Id = $id;";
        command.Parameters.AddWithValue("$coverImagePath", (object?)coverPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>« Vu ✓ »: the title leaves « À voir » for Collections, at <paramref name="tier"/>, with its poster (the
    /// same file: the work owns it now, which is why the row is removed outright and not put in the bin, whose purge
    /// would delete the poster). One transaction. Returns the new work's id, or null when the row is no longer in « À voir »
    /// (already filed or removed on another device): then nothing is added, never a second work. Same as the phone
    /// (collections/Watchlist.kt).</summary>
    public int? MoveToCollections(WatchlistItem item, Tier tier)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var tx = connection.BeginTransaction();
        // The row first: gone already, nothing is filed.
        using var delete = connection.CreateCommand();
        delete.Transaction = tx;
        delete.CommandText = "DELETE FROM WatchlistItem WHERE Id = $id AND DeletedAt IS NULL;";
        delete.Parameters.AddWithValue("$id", item.Id);
        if (delete.ExecuteNonQuery() == 0) return null;
        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText =
            """
            INSERT INTO Artwork (Title, Category, Tier, CreatedAt, CoverImagePath, WatchPriority)
            VALUES ($title, $category, $tier, $createdAt, $cover, 0);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$title", item.Title);
        // Films, Films d'animation, Séries or Anime/manga (WatchlistItem.SeenCategory, the same on the phone).
        insert.Parameters.AddWithValue("$category", (int)WatchlistItem.SeenCategory(item.Category));
        insert.Parameters.AddWithValue("$tier", (int)tier);
        insert.Parameters.AddWithValue("$createdAt", DateTime.Now.ToString("O"));
        insert.Parameters.AddWithValue("$cover", (object?)item.CoverImagePath ?? DBNull.Value);
        var id = Convert.ToInt32((long)insert.ExecuteScalar()!);
        tx.Commit();
        return id;
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM WatchlistItem WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static List<WatchlistItem> ReadAll(SqliteCommand command)
    {
        var results = new List<WatchlistItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new WatchlistItem
            {
                Id = reader.GetInt32(0),
                Title = reader.GetString(1),
                Category = (WatchlistCategory)reader.GetInt32(2),
                Priority = (WatchPriority)reader.GetInt32(3),
                CoverImagePath = reader.IsDBNull(4) ? null : reader.GetString(4),
                AddedAt = DateTime.Parse(reader.GetString(5)),
                AddedAtText = reader.GetString(5)
            });
        }
        return results;
    }
}
