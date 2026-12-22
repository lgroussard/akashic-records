using System.Globalization;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>Artists never suggested again (table MusicArtistBlock, synced with the phone): « Ne plus proposer cet
/// artiste » on a suggestion, undone in Réglages › Musique. The library's own songs of a blocked artist still play.</summary>
public sealed class MusicArtistBlockRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public MusicArtistBlockRepository(SqliteConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    /// <summary>The blocked artists, as written when blocked, oldest first. Empty on any error.</summary>
    public IReadOnlyList<string> All()
    {
        var list = new List<string>();
        try
        {
            using var connection = _connectionFactory.CreateOpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Artist FROM MusicArtistBlock ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read()) list.Add(reader.GetString(0));
        }
        catch (Exception) { }
        return list;
    }

    public void Add(string artist)
    {
        artist = artist.Trim();
        if (artist.Length == 0 || All().Any(a => a.Equals(artist, StringComparison.OrdinalIgnoreCase))) return;
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO MusicArtistBlock (Artist, BlockedAt) VALUES ($a, $at);";
        command.Parameters.AddWithValue("$a", artist);
        command.Parameters.AddWithValue("$at", DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    public void Remove(string artist)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM MusicArtistBlock WHERE Artist = $a COLLATE NOCASE;";
        command.Parameters.AddWithValue("$a", artist.Trim());
        command.ExecuteNonQuery();
    }
}
