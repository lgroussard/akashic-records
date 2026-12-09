using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class PhotoRepository
{
    private const string SelectColumns =
        "SELECT Id, ImagePath, Title, Description, TakenDate, Tags, IsFavorite, AlbumId, ImportedAt, VersionOfId FROM Photo WHERE DeletedAt IS NULL";

    private readonly SqliteConnectionFactory _connectionFactory;

    public PhotoRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(Photo photo)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO Photo (ImagePath, Title, Description, TakenDate, Tags, IsFavorite, AlbumId, ImportedAt, VersionOfId)
            VALUES ($imagePath, $title, $description, $takenDate, $tags, $isFavorite, $albumId, $importedAt, $versionOf);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$imagePath", photo.ImagePath);
        command.Parameters.AddWithValue("$title", photo.Title);
        command.Parameters.AddWithValue("$description", photo.Description);
        command.Parameters.AddWithValue("$takenDate", (object?)photo.TakenDate?.ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$tags", photo.Tags);
        command.Parameters.AddWithValue("$isFavorite", photo.IsFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$albumId", (object?)photo.AlbumId ?? DBNull.Value);
        command.Parameters.AddWithValue("$importedAt", photo.ImportedAt.ToString("O"));
        command.Parameters.AddWithValue("$versionOf", (object?)photo.VersionOfId ?? DBNull.Value);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    // Chronological, newest first: prefer the date the photo was taken, fall back to import time.
    public IReadOnlyList<Photo> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} ORDER BY COALESCE(TakenDate, ImportedAt) DESC;";
        return ReadAll(command);
    }

    public IReadOnlyList<Photo> GetByAlbum(int albumId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} AND AlbumId = $albumId ORDER BY COALESCE(TakenDate, ImportedAt) DESC;";
        command.Parameters.AddWithValue("$albumId", albumId);
        return ReadAll(command);
    }

    public IReadOnlyList<Photo> GetFavorites()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} AND IsFavorite = 1 ORDER BY COALESCE(TakenDate, ImportedAt) DESC;";
        return ReadAll(command);
    }

    public IReadOnlyList<Photo> Search(string query)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"{SelectColumns} AND (Title LIKE $q OR Tags LIKE $q OR Description LIKE $q) " +
            "ORDER BY COALESCE(TakenDate, ImportedAt) DESC;";
        command.Parameters.AddWithValue("$q", $"%{query}%");
        return ReadAll(command);
    }

    public Photo? GetById(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} AND Id = $id;";
        command.Parameters.AddWithValue("$id", id);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadPhoto(reader) : null;
    }

    public void UpdateMetadata(int id, string title, string description, DateTime? takenDate, string tags)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE Photo SET Title = $title, Description = $description, TakenDate = $takenDate, Tags = $tags WHERE Id = $id;";
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$description", description);
        command.Parameters.AddWithValue("$takenDate", (object?)takenDate?.ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$tags", tags);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void SetFavorite(int id, bool isFavorite)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Photo SET IsFavorite = $isFavorite WHERE Id = $id;";
        command.Parameters.AddWithValue("$isFavorite", isFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void SetAlbum(int id, int? albumId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Photo SET AlbumId = $albumId WHERE Id = $id;";
        command.Parameters.AddWithValue("$albumId", (object?)albumId ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>« Déplacer vers… »: several photos into one album (null = « Sans album »), in one go.</summary>
    public void SetAlbum(IReadOnlyCollection<int> ids, int? albumId)
    {
        if (ids.Count == 0) return;
        using var connection = _connectionFactory.CreateOpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE Photo SET AlbumId = $albumId WHERE Id = $id;";
            command.Parameters.AddWithValue("$albumId", (object?)albumId ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>The selection bar's « ★ »: several photos made favourites (or not) in one go.</summary>
    public void SetFavorite(IReadOnlyCollection<int> ids, bool isFavorite) => SetEach(ids, "IsFavorite", isFavorite ? 1 : 0);

    /// <summary>The selection bar's « Changer la date… »: the same taken date for several photos.</summary>
    public void SetTakenDate(IReadOnlyCollection<int> ids, DateTime? takenDate) => SetEach(ids, "TakenDate", takenDate?.ToString("O"));

    private void SetEach(IReadOnlyCollection<int> ids, string column, object? value)
    {
        if (ids.Count == 0) return;
        using var connection = _connectionFactory.CreateOpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE Photo SET {column} = $value WHERE Id = $id;";
            command.Parameters.AddWithValue("$value", value ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // The pictures that came from this one keep living: their link goes empty (the column's ON DELETE SET NULL,
    // written out as well so it holds whatever the connection's foreign-key setting).
    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var transaction = connection.BeginTransaction();
        using (var unlink = connection.CreateCommand())
        {
            unlink.Transaction = transaction;
            unlink.CommandText = "UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = $id;";
            unlink.Parameters.AddWithValue("$id", id);
            unlink.ExecuteNonQuery();
        }
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM Photo WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>
    /// « Autres versions »: every photo linked to this one through VersionOfId, whichever way (the picture it came
    /// from, the versions kept apart from it, its ×4 copies, and theirs), without this one. Oldest first.
    /// </summary>
    public IReadOnlyList<Photo> GetLinked(int id) => Linked(GetAll(), id);

    /// <summary>Same as <see cref="GetLinked"/>, over photos already loaded.</summary>
    public static IReadOnlyList<Photo> Linked(IReadOnlyList<Photo> all, int id)
    {
        var byId = all.ToDictionary(p => p.Id);
        if (!byId.ContainsKey(id)) return [];
        var children = all.Where(p => p.VersionOfId is not null).ToLookup(p => p.VersionOfId!.Value);
        var seen = new HashSet<int> { id };
        var queue = new Queue<int>([id]);
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            if (byId[at].VersionOfId is int up && byId.ContainsKey(up) && seen.Add(up)) queue.Enqueue(up);
            foreach (var child in children[at])
                if (seen.Add(child.Id)) queue.Enqueue(child.Id);
        }
        seen.Remove(id);
        return all.Where(p => seen.Contains(p.Id)).OrderBy(p => p.ImportedAt).ThenBy(p => p.Id).ToList();
    }

    private static IReadOnlyList<Photo> ReadAll(SqliteCommand command)
    {
        var results = new List<Photo>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadPhoto(reader));
        }
        return results;
    }

    private static Photo ReadPhoto(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        ImagePath = reader.GetString(1),
        Title = reader.GetString(2),
        Description = reader.GetString(3),
        TakenDate = reader.IsDBNull(4) ? null : DateTime.Parse(reader.GetString(4)),
        Tags = reader.GetString(5),
        IsFavorite = reader.GetInt32(6) != 0,
        AlbumId = reader.IsDBNull(7) ? null : reader.GetInt32(7),
        ImportedAt = DateTime.Parse(reader.GetString(8)),
        VersionOfId = reader.IsDBNull(9) ? null : reader.GetInt32(9),
    };
}
