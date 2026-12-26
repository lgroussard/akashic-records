using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class TransitionStepRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public TransitionStepRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(TransitionStep step)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO TransitionStep (TransitionId, Text, IsDone, SortOrder, CreatedAt, DoneAt, IsFact)
            VALUES ($transitionId, $text, $isDone, $sortOrder, $createdAt, $doneAt, $isFact);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$transitionId", step.TransitionId);
        command.Parameters.AddWithValue("$text", step.Text);
        command.Parameters.AddWithValue("$isDone", step.IsDone ? 1 : 0);
        command.Parameters.AddWithValue("$sortOrder", step.SortOrder);
        command.Parameters.AddWithValue("$isFact", step.IsFact ? 1 : 0);
        command.Parameters.AddWithValue("$createdAt", Iso(step.CreatedAt ?? DateTime.Now));
        command.Parameters.AddWithValue("$doneAt", step.IsDone ? (object)Iso(step.DoneAt ?? DateTime.Now) : DBNull.Value);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public IReadOnlyList<TransitionStep> GetByTransition(int transitionId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, TransitionId, Text, IsDone, SortOrder, CreatedAt, DoneAt, IsFact, Effort, EffortAt, EffortSince, EffortCount, AskedAt, AskOpen, AskMisses FROM TransitionStep WHERE TransitionId = $transitionId AND DeletedAt IS NULL ORDER BY SortOrder;";
        command.Parameters.AddWithValue("$transitionId", transitionId);

        var results = new List<TransitionStep>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadStep(reader));
        }
        return results;
    }

    public void SetDone(int id, bool isDone)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        // Marking it done records today; unmarking clears the date.
        command.CommandText = "UPDATE TransitionStep SET IsDone = $isDone, DoneAt = $doneAt WHERE Id = $id;";
        command.Parameters.AddWithValue("$isDone", isDone ? 1 : 0);
        command.Parameters.AddWithValue("$doneAt", isDone ? Iso(DateTime.Now) : DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // The date picked by hand for a done step (the day only, at midnight, like the phone's dateIso).
    public void SetDoneAt(int id, DateTime doneAt)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE TransitionStep SET DoneAt = $doneAt WHERE Id = $id AND IsDone = 1;";
        command.Parameters.AddWithValue("$doneAt", Iso(doneAt.Date));
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // The phone's shape ("2026-12-09T14:03:00.0000000", no offset), so both sides write the same text.
    private static string Iso(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Unspecified).ToString("O");

    internal static string? IsoOrNull(DateTime? value) => value is { } v ? Iso(v) : null;

    internal static DateTime? ReadDate(SqliteDataReader reader, int ordinal) =>
        !reader.IsDBNull(ordinal) && DateTime.TryParse(reader.GetString(ordinal), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var value) ? value : null;

    /// <summary>A habit, or a fact ticked once it happened.</summary>
    public void SetFact(int id, bool isFact)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE TransitionStep SET IsFact = $isFact, AskOpen = 0 WHERE Id = $id;";
        command.Parameters.AddWithValue("$isFact", isFact ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>The answer and the card of a level (the fields Paliers changes), nothing else of the row.</summary>
    public void SaveAsk(TransitionStep step)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE TransitionStep SET Effort = $effort, EffortAt = $effortAt, EffortSince = $effortSince, EffortCount = $effortCount,
                AskedAt = $askedAt, AskOpen = $askOpen, AskMisses = $askMisses WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$effort", (object?)step.Effort ?? DBNull.Value);
        command.Parameters.AddWithValue("$effortAt", (object?)IsoOrNull(step.EffortAt) ?? DBNull.Value);
        command.Parameters.AddWithValue("$effortSince", (object?)IsoOrNull(step.EffortSince) ?? DBNull.Value);
        command.Parameters.AddWithValue("$effortCount", step.EffortCount);
        command.Parameters.AddWithValue("$askedAt", (object?)IsoOrNull(step.AskedAt) ?? DBNull.Value);
        command.Parameters.AddWithValue("$askOpen", step.AskOpen ? 1 : 0);
        command.Parameters.AddWithValue("$askMisses", step.AskMisses);
        command.Parameters.AddWithValue("$id", step.Id);
        command.ExecuteNonQuery();
    }

    /// <summary>The user answered or moved a level: the cards may come again (see Paliers.SilentAfter).</summary>
    public void ClearMisses()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE TransitionStep SET AskMisses = 0, AskOpen = 0 WHERE AskMisses <> 0 OR AskOpen <> 0;";
        command.ExecuteNonQuery();
    }

    public void UpdateText(int id, string text)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE TransitionStep SET Text = $text WHERE Id = $id;";
        command.Parameters.AddWithValue("$text", text);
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
            command.CommandText = "UPDATE TransitionStep SET SortOrder = $order WHERE Id = $id AND SortOrder <> $order;";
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
        command.CommandText = "DELETE FROM TransitionStep WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static TransitionStep ReadStep(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        TransitionId = reader.GetInt32(1),
        Text = reader.GetString(2),
        IsDone = reader.GetInt32(3) != 0,
        SortOrder = reader.GetInt32(4),
        CreatedAt = ReadDate(reader, 5),
        DoneAt = ReadDate(reader, 6),
        IsFact = reader.GetInt32(7) != 0,
        Effort = reader.IsDBNull(8) ? null : reader.GetInt32(8),
        EffortAt = ReadDate(reader, 9),
        EffortSince = ReadDate(reader, 10),
        EffortCount = reader.GetInt32(11),
        AskedAt = ReadDate(reader, 12),
        AskOpen = reader.GetInt32(13) != 0,
        AskMisses = reader.GetInt32(14)
    };
}
