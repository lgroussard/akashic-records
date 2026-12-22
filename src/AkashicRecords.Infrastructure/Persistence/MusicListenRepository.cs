using System.Globalization;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>The songs heard (table MusicListen, synced with the phone): written as each song ends, read for the suggestions.</summary>
public sealed class MusicListenRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public MusicListenRepository(SqliteConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public void Add(MusicListen listen)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO MusicListen (Artist, Title, PlayedAt, Skipped) VALUES ($a, $t, $at, $s);";
        command.Parameters.AddWithValue("$a", listen.Artist);
        command.Parameters.AddWithValue("$t", listen.Title);
        // Milliseconds: the sync matches a listen by PlayedAt + Title, so two devices never collide.
        command.Parameters.AddWithValue("$at", listen.PlayedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$s", listen.Skipped ? 1 : 0);
        command.ExecuteNonQuery();
    }

    /// <summary>The listens of the last <paramref name="days"/> days.</summary>
    public IReadOnlyList<MusicListen> Recent(int days = 365)
    {
        var list = new List<MusicListen>();
        try
        {
            using var connection = _connectionFactory.CreateOpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Artist, Title, PlayedAt, Skipped FROM MusicListen;";
            using var reader = command.ExecuteReader();
            var since = DateTime.Now.AddDays(-days);
            while (reader.Read())
            {
                if (!DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
                var local = at.LocalDateTime;
                if (local < since) continue;
                list.Add(new MusicListen(reader.GetString(0), reader.GetString(1), local, reader.GetInt64(3) != 0));
            }
        }
        catch
        {
            // No history (table missing in an old slot copy, unreadable row): suggestions simply go without it.
        }
        return list;
    }
}
