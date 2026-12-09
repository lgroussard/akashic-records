using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

public sealed class PoemRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public PoemRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public int Add(Poem poem)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO Poem (RecueilId, Title, Text, Tags, ImagePath, CreatedAt, TextAlignment, Margin, FontSize, FontFamily, Bold, Italic, RichContent, EditorWidth)
            VALUES ($recueilId, $title, $text, $tags, $imagePath, $createdAt, $textAlignment, $margin, $fontSize, $fontFamily, $bold, $italic, $richContent, $editorWidth);
            SELECT last_insert_rowid();
            """;
        AddParameters(command, poem);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public IReadOnlyList<Poem> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        // A poem whose recueil is in the Akashic bin keeps pointing at it (restoring the recueil brings its poems
        // back into it) and meanwhile shows in « Sans classement », the catch-all (its oldest row of that title).
        command.CommandText =
            """
            SELECT p.Id,
                   CASE WHEN r.DeletedAt IS NOT NULL
                        THEN (SELECT c.Id FROM Recueil c WHERE c.Title = 'Sans classement' AND c.DeletedAt IS NULL ORDER BY c.Id LIMIT 1)
                        ELSE p.RecueilId END,
                   p.Title, p.Text, p.Tags, p.ImagePath, p.CreatedAt, p.TextAlignment, p.Margin, p.FontSize, p.FontFamily, p.Bold, p.Italic,
                   p.RichContent, p.EditorWidth
            FROM Poem p LEFT JOIN Recueil r ON r.Id = p.RecueilId
            WHERE p.DeletedAt IS NULL ORDER BY p.Title;
            """;

        var results = new List<Poem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadPoem(reader));
        }
        return results.OrderBy(p => p.Title, FrenchOrder.Comparer).ToList();
    }

    public Poem? GetById(int id) => GetAll().FirstOrDefault(p => p.Id == id);

    public void Update(int id, int? recueilId, string title, string text, string tags)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        // A poem whose recueil is in the bin is read with « Sans classement » in its place (GetAll): saving it back with
        // that stand-in keeps the binned recueil, so restoring the recueil still brings the poem back into it.
        command.CommandText =
            """
            UPDATE Poem SET
                RecueilId = CASE
                    WHEN EXISTS (SELECT 1 FROM Recueil r WHERE r.Id = Poem.RecueilId AND r.DeletedAt IS NOT NULL)
                         AND $recueilId IS (SELECT c.Id FROM Recueil c WHERE c.Title = 'Sans classement' AND c.DeletedAt IS NULL ORDER BY c.Id LIMIT 1)
                    THEN RecueilId ELSE $recueilId END,
                Title = $title, Text = $text, Tags = $tags
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$recueilId", (object?)recueilId ?? DBNull.Value);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$tags", tags);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>« écrit le »: the day a poem was written, changed by hand (PC and phone).</summary>
    /// <summary>
    /// « écrit le »: the poem's new CreatedAt. Its « Vers manquant » card (LearnCard, ItemKey = the poem's CreatedAt)
    /// follows in the same transaction: the same row, so the sync sends an edit of it, not a new card. Left alone when
    /// another card already holds the new key. Same as the phone (journaux/PoemFormat.kt saveWrittenDay).
    /// </summary>
    public void UpdateCreatedAt(int id, DateTime createdAt)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            UPDATE LearnCard SET ItemKey = $createdAt, UpdatedAt = $now
            WHERE Game = 'vers' AND ItemKey = (SELECT CreatedAt FROM Poem WHERE Id = $id) AND ItemKey <> $createdAt
              AND NOT EXISTS (SELECT 1 FROM LearnCard WHERE Game = 'vers' AND ItemKey = $createdAt);
            UPDATE Poem SET CreatedAt = $createdAt WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$createdAt", createdAt.ToString("O"));
        command.Parameters.AddWithValue("$now", DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        tx.Commit();
    }

    public void UpdateImage(int id, string? imagePath)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Poem SET ImagePath = $imagePath WHERE Id = $id;";
        command.Parameters.AddWithValue("$imagePath", (object?)imagePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // Convenience overload used by the poem editor, which only changes alignment + margin.
    // Font size, family, bold, italic and line spacing are left untouched.
    public void UpdateFormatting(int id, string textAlignment, double margin)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE Poem
            SET TextAlignment = $textAlignment, Margin = $margin
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$textAlignment", textAlignment);
        command.Parameters.AddWithValue("$margin", margin);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void UpdateFormatting(int id, string textAlignment, double margin, double fontSize, string fontFamily, bool bold, bool italic)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Poem SET TextAlignment = $textAlignment, Margin = $margin, FontSize = $fontSize, FontFamily = $fontFamily, Bold = $bold, Italic = $italic WHERE Id = $id;";
        command.Parameters.AddWithValue("$textAlignment", textAlignment);
        command.Parameters.AddWithValue("$margin", margin);
        command.Parameters.AddWithValue("$fontSize", fontSize);
        command.Parameters.AddWithValue("$fontFamily", fontFamily);
        command.Parameters.AddWithValue("$bold", bold ? 1 : 0);
        command.Parameters.AddWithValue("$italic", italic ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // The two editor layout axes — window width and inner page margin — live apart from the font/alignment
    // update, so nudging either rewrites only these two columns.
    public void UpdateLayout(int id, double margin, double editorWidth)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Poem SET Margin = $margin, EditorWidth = $editorWidth WHERE Id = $id;";
        command.Parameters.AddWithValue("$margin", margin);
        command.Parameters.AddWithValue("$editorWidth", editorWidth);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // Persists the poem body: plain Text (for search) + the XAML-serialized rich content (per-letter styling).
    public void UpdateRichContent(int id, string text, string richContent)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Poem SET Text = $text, RichContent = $richContent WHERE Id = $id;";
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$richContent", richContent);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // Folds every still-orphaned poem (RecueilId NULL) into the catch-all. The always-present "Sans
    // classement" recueil is the one home for an unfiled poem — nothing should float free of it — so a
    // legacy NULL row is adopted into it rather than left to haunt the shelf as a standalone. Idempotent:
    // once adopted, the WHERE clause matches nothing and the statement is a no-op.
    public void AssignUnassignedToRecueil(int recueilId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Poem SET RecueilId = $recueilId WHERE RecueilId IS NULL;";
        command.Parameters.AddWithValue("$recueilId", recueilId);
        command.ExecuteNonQuery();
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Poem WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // Unassigns every poem that belongs to a deleted recueil, so no poem is orphaned.
    public void ClearRecueilForRecueilId(int recueilId)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Poem SET RecueilId = NULL WHERE RecueilId = $recueilId;";
        command.Parameters.AddWithValue("$recueilId", recueilId);
        command.ExecuteNonQuery();
    }

    private static void AddParameters(SqliteCommand command, Poem poem)
    {
        command.Parameters.AddWithValue("$recueilId", (object?)poem.RecueilId ?? DBNull.Value);
        command.Parameters.AddWithValue("$title", poem.Title);
        command.Parameters.AddWithValue("$text", poem.Text);
        command.Parameters.AddWithValue("$tags", poem.Tags);
        command.Parameters.AddWithValue("$imagePath", (object?)poem.ImagePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdAt", poem.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$textAlignment", poem.TextAlignment);
        command.Parameters.AddWithValue("$margin", poem.Margin);
        command.Parameters.AddWithValue("$fontSize", poem.FontSize);
        command.Parameters.AddWithValue("$fontFamily", poem.FontFamily);
        command.Parameters.AddWithValue("$bold", poem.Bold ? 1 : 0);
        command.Parameters.AddWithValue("$italic", poem.Italic ? 1 : 0);
        command.Parameters.AddWithValue("$richContent", poem.RichContent);
        command.Parameters.AddWithValue("$editorWidth", poem.EditorWidth);
    }

    private static Poem ReadPoem(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        RecueilId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
        Title = reader.GetString(2),
        Text = reader.GetString(3),
        Tags = reader.GetString(4),
        ImagePath = reader.IsDBNull(5) ? null : reader.GetString(5),
        CreatedAt = DateTime.Parse(reader.GetString(6)),
        TextAlignment = reader.GetString(7),
        Margin = reader.GetDouble(8),
        FontSize = reader.GetDouble(9),
        FontFamily = reader.GetString(10),
        Bold = reader.GetInt32(11) != 0,
        Italic = reader.GetInt32(12) != 0,
        RichContent = reader.GetString(13),
        EditorWidth = reader.GetDouble(14)
    };
}
