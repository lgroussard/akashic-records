using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class ArtworkRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public ArtworkRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(Artwork artwork)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO Artwork (Title, Category, Tier, CreatedAt, CoverImagePath)
            VALUES ($title, $category, $tier, $createdAt, $coverImagePath);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$title", artwork.Title);
        command.Parameters.AddWithValue("$category", (int)artwork.Category);
        command.Parameters.AddWithValue("$tier", (int)artwork.Tier);
        command.Parameters.AddWithValue("$createdAt", artwork.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$coverImagePath", (object?)artwork.CoverImagePath ?? DBNull.Value);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public IReadOnlyList<Artwork> GetByCategory(ArtworkCategory category)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Title, Category, Tier, CreatedAt, CoverImagePath FROM Artwork WHERE Category = $category AND DeletedAt IS NULL ORDER BY Title;";
        command.Parameters.AddWithValue("$category", (int)category);

        var results = new List<Artwork>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadArtwork(reader));
        }
        return results.OrderBy(a => a.Title, FrenchOrder.Comparer).ToList();
    }

    public Artwork? GetById(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Title, Category, Tier, CreatedAt, CoverImagePath FROM Artwork WHERE Id = $id AND DeletedAt IS NULL;";
        command.Parameters.AddWithValue("$id", id);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadArtwork(reader) : null;
    }

    public void UpdateTier(int id, Tier tier)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Artwork SET Tier = $tier WHERE Id = $id;";
        command.Parameters.AddWithValue("$tier", (int)tier);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void UpdateCoverImage(int id, string? coverImagePath)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Artwork SET CoverImagePath = $coverImagePath WHERE Id = $id;";
        command.Parameters.AddWithValue("$coverImagePath", (object?)coverImagePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void UpdateTitle(int id, string title)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Artwork SET Title = $title WHERE Id = $id;";
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Artwork WHERE Id = $id AND DeletedAt IS NULL;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static Artwork ReadArtwork(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        Title = reader.GetString(1),
        Category = (ArtworkCategory)reader.GetInt32(2),
        Tier = (Tier)reader.GetInt32(3),
        CreatedAt = DateTime.Parse(reader.GetString(4)),
        CoverImagePath = reader.IsDBNull(5) ? null : reader.GetString(5)
    };
}
