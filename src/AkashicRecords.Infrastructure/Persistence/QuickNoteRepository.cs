using System.Globalization;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>The quick notes (table QuickNote, same columns as the phone's Room v10). Pinned first, then the latest changed.</summary>
public sealed class QuickNoteRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public QuickNoteRepository(SqliteConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public IReadOnlyList<QuickNote> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Text, IsChecklist, IsPinned, CreatedAt, UpdatedAt FROM QuickNote WHERE DeletedAt IS NULL ORDER BY IsPinned DESC, UpdatedAt DESC, Id DESC;";
        var results = new List<QuickNote>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new QuickNote
            {
                Id = reader.GetInt32(0),
                Text = reader.GetString(1),
                IsChecklist = reader.GetInt64(2) != 0,
                IsPinned = reader.GetInt64(3) != 0,
                CreatedAt = Date(reader.GetString(4)),
                UpdatedAt = Date(reader.GetString(5)),
            });
        }
        return results;
    }

    public int Add(QuickNote note)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO QuickNote (Text, IsChecklist, IsPinned, CreatedAt, UpdatedAt)
            VALUES ($text, $checklist, $pinned, $created, $updated);
            SELECT last_insert_rowid();
            """;
        Bind(command, note);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public void Update(QuickNote note)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE QuickNote SET Text = $text, IsChecklist = $checklist, IsPinned = $pinned, UpdatedAt = $updated WHERE Id = $id;";
        Bind(command, note);
        command.Parameters.AddWithValue("$id", note.Id);
        command.ExecuteNonQuery();
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM QuickNote WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static void Bind(Microsoft.Data.Sqlite.SqliteCommand command, QuickNote note)
    {
        command.Parameters.AddWithValue("$text", note.Text);
        command.Parameters.AddWithValue("$checklist", note.IsChecklist ? 1 : 0);
        command.Parameters.AddWithValue("$pinned", note.IsPinned ? 1 : 0);
        command.Parameters.AddWithValue("$created", note.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$updated", note.UpdatedAt.ToString("O"));
    }

    private static DateTime Date(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.MinValue;
}
