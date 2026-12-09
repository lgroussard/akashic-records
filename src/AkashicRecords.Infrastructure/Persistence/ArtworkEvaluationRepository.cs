using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class ArtworkEvaluationRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public ArtworkEvaluationRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    // One score per artwork and axis: changes the existing one in place (an edit for the sync, not a delete + a new row).
    public void Set(int artworkId, int axisId, int score)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE ArtworkEvaluation SET Score = $score WHERE ArtworkId = $artworkId AND AxisId = $axisId;
            INSERT INTO ArtworkEvaluation (ArtworkId, AxisId, Score) SELECT $artworkId, $axisId, $score
                WHERE NOT EXISTS (SELECT 1 FROM ArtworkEvaluation WHERE ArtworkId = $artworkId AND AxisId = $axisId);
            """;
        command.Parameters.AddWithValue("$artworkId", artworkId);
        command.Parameters.AddWithValue("$axisId", axisId);
        command.Parameters.AddWithValue("$score", score);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<ArtworkEvaluation> GetByArtwork(int artworkId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, ArtworkId, AxisId, Score FROM ArtworkEvaluation WHERE ArtworkId = $artworkId;";
        command.Parameters.AddWithValue("$artworkId", artworkId);

        var results = new List<ArtworkEvaluation>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new ArtworkEvaluation
            {
                Id = reader.GetInt32(0),
                ArtworkId = reader.GetInt32(1),
                AxisId = reader.GetInt32(2),
                Score = reader.GetInt32(3)
            });
        }
        return results;
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ArtworkEvaluation WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }
}
