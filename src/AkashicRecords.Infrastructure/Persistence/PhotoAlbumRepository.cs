using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class PhotoAlbumRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public PhotoAlbumRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(PhotoAlbum album)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO PhotoAlbum (Name, CreatedAt)
            VALUES ($name, $createdAt);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$name", album.Name);
        command.Parameters.AddWithValue("$createdAt", album.CreatedAt.ToString("O"));
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public IReadOnlyList<PhotoAlbum> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        // An album in the Akashic bin (DeletedAt) is left out; a put-away one (HiddenAt) is listed, IsHidden set.
        command.CommandText = "SELECT Id, Name, CreatedAt, HiddenAt FROM PhotoAlbum WHERE DeletedAt IS NULL ORDER BY Name;";

        var results = new List<PhotoAlbum>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadAlbum(reader));
        }
        return results.OrderBy(a => a.Name, FrenchOrder.Comparer).ToList();
    }

    /// <summary>« Ranger l'album » (true) / « Ressortir » (false). The album and its photos stay as they are; the column
    /// travels like any other (the phone has the same).</summary>
    public void SetHidden(int id, bool hidden)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE PhotoAlbum SET HiddenAt = $at WHERE Id = $id;";
        command.Parameters.AddWithValue("$at", hidden ? AkashicBin.Stamp(DateTime.Now) : DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>« Renommer… »: a new name for the album (its photos stay in it).</summary>
    public void Rename(int id, string name)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE PhotoAlbum SET Name = $name WHERE Id = $id;";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM PhotoAlbum WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static PhotoAlbum ReadAlbum(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        Name = reader.GetString(1),
        CreatedAt = DateTime.Parse(reader.GetString(2)),
        HiddenAt = reader.IsDBNull(3) ? null : AkashicBin.ParseStamp(reader.GetString(3)),
    };
}
