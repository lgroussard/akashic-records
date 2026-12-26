using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class ProjectTaskRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public ProjectTaskRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(ProjectTask task)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO ProjectTask (ProjectId, Text, IsDone, SortOrder, IsStage, StageId, DoneAt)
            VALUES ($projectId, $text, $isDone, $sortOrder, $isStage, $stageId, $doneAt);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$projectId", task.ProjectId);
        command.Parameters.AddWithValue("$text", task.Text);
        command.Parameters.AddWithValue("$isDone", task.IsDone ? 1 : 0);
        command.Parameters.AddWithValue("$sortOrder", task.SortOrder);
        command.Parameters.AddWithValue("$isStage", task.IsStage ? 1 : 0);
        command.Parameters.AddWithValue("$stageId", (object?)task.StageId ?? DBNull.Value);
        command.Parameters.AddWithValue("$doneAt", (object?)TransitionStepRepository.IsoOrNull(task.IsDone ? task.DoneAt : null) ?? DBNull.Value);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    /// <summary>Every line of the project, its stages included (ProjectStages tells them apart).</summary>
    public IReadOnlyList<ProjectTask> GetByProject(int projectId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, ProjectId, Text, IsDone, SortOrder, IsStage, StageId, DoneAt FROM ProjectTask WHERE ProjectId = $projectId AND DeletedAt IS NULL ORDER BY SortOrder;";
        command.Parameters.AddWithValue("$projectId", projectId);

        var results = new List<ProjectTask>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadTask(reader));
        }
        return results;
    }

    public void SetDone(int id, bool isDone)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE ProjectTask SET IsDone = $isDone, DoneAt = $doneAt WHERE Id = $id;";
        command.Parameters.AddWithValue("$doneAt", (object?)TransitionStepRepository.IsoOrNull(isDone ? DateTime.Now : null) ?? DBNull.Value);
        command.Parameters.AddWithValue("$isDone", isDone ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void UpdateText(int id, string text)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE ProjectTask SET Text = $text WHERE Id = $id;";
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>The stage a task belongs to (null: none).</summary>
    public void SetStage(int id, int? stageId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE ProjectTask SET StageId = $stageId WHERE Id = $id;";
        command.Parameters.AddWithValue("$stageId", (object?)stageId ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Lines moved by hand (Alt+↑/↓): each id takes its index in [ids] as SortOrder, in one transaction.</summary>
    public void SetOrder(IReadOnlyList<int> ids)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var transaction = connection.BeginTransaction();
        for (var i = 0; i < ids.Count; i++)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE ProjectTask SET SortOrder = $order WHERE Id = $id AND SortOrder <> $order;";
            command.Parameters.AddWithValue("$order", i);
            command.Parameters.AddWithValue("$id", ids[i]);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ProjectTask WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static ProjectTask ReadTask(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        ProjectId = reader.GetInt32(1),
        Text = reader.GetString(2),
        IsDone = reader.GetInt32(3) != 0,
        SortOrder = reader.GetInt32(4),
        IsStage = reader.GetInt32(5) != 0,
        StageId = reader.IsDBNull(6) ? null : reader.GetInt32(6),
        DoneAt = TransitionStepRepository.ReadDate(reader, 7)
    };
}
