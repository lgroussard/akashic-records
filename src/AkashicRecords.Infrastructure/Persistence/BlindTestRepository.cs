using System.Globalization;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>The finished games of « Blind test » (Musique). Same table on the phone (data/BlindTests.kt), synchronised:
/// a record beaten on one is the record on both.</summary>
public sealed class BlindTestRepository(SqliteConnectionFactory factory)
{
    public void Add(BlindTestResult result)
    {
        using var c = factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO BlindTestGame (PlayedAt, Source, Hard, Songs, Score) VALUES ($at, $source, $hard, $songs, $score);";
        cmd.Parameters.AddWithValue("$at", result.PlayedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$source", result.Source);
        cmd.Parameters.AddWithValue("$hard", result.Hard ? 1 : 0);
        cmd.Parameters.AddWithValue("$songs", result.Songs);
        cmd.Parameters.AddWithValue("$score", result.Score);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<BlindTestResult> GetAll()
    {
        using var c = factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT PlayedAt, Source, Hard, Songs, Score FROM BlindTestGame ORDER BY PlayedAt DESC, Id DESC;";
        using var r = cmd.ExecuteReader();
        var all = new List<BlindTestResult>();
        while (r.Read())
            all.Add(new BlindTestResult(
                DateTime.TryParse(r.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : DateTime.MinValue,
                r.GetString(1), r.GetInt32(2) != 0, r.GetInt32(3), r.GetInt32(4)));
        return all;
    }
}
