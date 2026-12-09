using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>Art › Inspirations (Inspiration, see Domain/Inspiration.cs). Same table on the phone (data/Wishes.kt), synced;
/// a removed card goes to the Akashic bin (« Inspiration »).</summary>
public sealed class InspirationRepository
{
    private readonly SqliteConnectionFactory _factory;

    public InspirationRepository(SqliteConnectionFactory factory) => _factory = factory;

    private static string Now() => DateTime.Now.ToString("O");

    public int Add(Inspiration item)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Inspiration (Kind, Title, Body, Author, Tags, CreatedAt, UpdatedAt)
            VALUES ($kind, $title, $body, $author, $tags, $created, $created);
            SELECT last_insert_rowid();
            """;
        if (item.CreatedAt.Length == 0) item.CreatedAt = Now();
        item.UpdatedAt = item.CreatedAt;
        Bind(cmd, item);
        cmd.Parameters.AddWithValue("$created", item.CreatedAt);
        item.Id = Convert.ToInt32((long)cmd.ExecuteScalar()!);
        return item.Id;
    }

    public void Update(Inspiration item)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE Inspiration SET Kind = $kind, Title = $title, Body = $body, Author = $author, Tags = $tags, UpdatedAt = $now WHERE Id = $id";
        item.UpdatedAt = Now();
        Bind(cmd, item);
        cmd.Parameters.AddWithValue("$now", item.UpdatedAt);
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.ExecuteNonQuery();
    }

    private static void Bind(Microsoft.Data.Sqlite.SqliteCommand cmd, Inspiration item)
    {
        cmd.Parameters.AddWithValue("$kind", item.Kind);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$body", item.Body);
        cmd.Parameters.AddWithValue("$author", string.IsNullOrWhiteSpace(item.Author) ? DBNull.Value : item.Author.Trim());
        cmd.Parameters.AddWithValue("$tags", item.Tags);
    }

    /// <summary>To the Akashic bin (« Inspiration »).</summary>
    public void Delete(int id) => new AkashicBin(_factory).Put("Inspiration", id);

    /// <summary>The cards in use (not in the bin), the newest first.</summary>
    public IReadOnlyList<Inspiration> GetAll()
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, Kind, Title, Body, Author, Tags, CreatedAt, UpdatedAt FROM Inspiration WHERE DeletedAt IS NULL ORDER BY CreatedAt DESC";
        var list = new List<Inspiration>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Inspiration
            {
                Id = r.GetInt32(0), Kind = r.GetString(1), Title = r.GetString(2), Body = r.GetString(3),
                Author = r.IsDBNull(4) ? null : r.GetString(4), Tags = r.GetString(5), CreatedAt = r.GetString(6), UpdatedAt = r.GetString(7),
            });
        return list;
    }

    public Inspiration? GetById(int id) => GetAll().FirstOrDefault(i => i.Id == id);
}
