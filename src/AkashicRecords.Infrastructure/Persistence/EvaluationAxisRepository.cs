using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class EvaluationAxisRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public EvaluationAxisRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(EvaluationAxis axis)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO EvaluationAxis (Name) VALUES ($name);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$name", axis.Name);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public IReadOnlyList<EvaluationAxis> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name FROM EvaluationAxis ORDER BY Name;";

        var results = new List<EvaluationAxis>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new EvaluationAxis { Id = reader.GetInt32(0), Name = reader.GetString(1) });
        }
        return results.OrderBy(a => a.Name, FrenchOrder.Comparer).ToList();
    }

    /// <summary>Renames an axis. Refused (false) when another axis already has that name (names are the sync's match key).</summary>
    public bool Rename(int id, string name)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT Name FROM EvaluationAxis WHERE Id <> $id;";
            check.Parameters.AddWithValue("$id", id);
            using var reader = check.ExecuteReader();
            while (reader.Read())
                if (string.Equals(reader.GetString(0).Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase)) return false;
        }
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE EvaluationAxis SET Name = $name WHERE Id = $id;";
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>How many works are scored on each axis (axes nobody uses are absent).</summary>
    public IReadOnlyDictionary<int, int> UsageCounts()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT AxisId, COUNT(*) FROM ArtworkEvaluation GROUP BY AxisId;";
        var counts = new Dictionary<int, int>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) counts[reader.GetInt32(0)] = reader.GetInt32(1);
        return counts;
    }

    /// <summary>The axes already used by a work of <paramref name="category"/>.</summary>
    public IReadOnlySet<int> UsedInCategory(ArtworkCategory category)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT DISTINCT e.AxisId FROM ArtworkEvaluation e JOIN Artwork a ON a.Id = e.ArtworkId WHERE a.Category = $category AND a.DeletedAt IS NULL;";
        command.Parameters.AddWithValue("$category", (int)category);
        var ids = new HashSet<int>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetInt32(0));
        return ids;
    }

    /// <summary>The axes for a work of <paramref name="category"/>: those already used in that category first, then the
    /// others, each group in French order (same rule as the phone: AxisOrder).</summary>
    public IReadOnlyList<EvaluationAxis> GetForCategory(ArtworkCategory category)
    {
        var used = UsedInCategory(category);
        return AxisOrder.UsedFirst(GetAll(), a => a.Name, a => used.Contains(a.Id));
    }

    public void Delete(int id)
    {
        // Its scores go with it, as explicit deletes (the sync sees each row removed), then the axis.
        using var connection = _connectionFactory.CreateOpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "DELETE FROM ArtworkEvaluation WHERE AxisId = $id; DELETE FROM EvaluationAxis WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        tx.Commit();
    }
}
