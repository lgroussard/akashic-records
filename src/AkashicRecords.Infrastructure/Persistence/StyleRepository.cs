using System.Globalization;
using System.Text;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// The styles (table Style, same columns as the phone's Room table). `Layers` is stored as text, one file per line:
/// "path\tstrength\tlabel", the strength in invariant culture.
/// </summary>
public sealed class StyleRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public StyleRepository(SqliteConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public IReadOnlyList<ImageStyle> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, Trigger, Words, Layers, CreatedAt, UpdatedAt FROM Style ORDER BY Name COLLATE NOCASE, Id;";
        var results = new List<ImageStyle>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new ImageStyle
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Trigger = reader.GetString(2),
                Words = reader.GetString(3),
                Layers = ParseLayers(reader.GetString(4)),
                CreatedAt = Date(reader.GetString(5)),
                UpdatedAt = Date(reader.GetString(6)),
            });
        }
        return results;
    }

    public int Add(ImageStyle style)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO Style (Name, Trigger, Words, Layers, CreatedAt, UpdatedAt)
            VALUES ($name, $trigger, $words, $layers, $created, $updated);
            SELECT last_insert_rowid();
            """;
        Bind(command, style);
        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public void Update(ImageStyle style)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Style SET Name = $name, Trigger = $trigger, Words = $words, Layers = $layers, UpdatedAt = $updated WHERE Id = $id;";
        Bind(command, style);
        command.Parameters.AddWithValue("$id", style.Id);
        command.ExecuteNonQuery();
    }

    public void Delete(int id)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Style WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public static string FormatLayers(IEnumerable<StyleLayer> layers)
    {
        var text = new StringBuilder();
        foreach (var l in layers)
        {
            if (text.Length > 0) text.Append('\n');
            text.Append(l.Path).Append('\t').Append(l.Strength.ToString("0.###", CultureInfo.InvariantCulture)).Append('\t')
                .Append(l.Label.Replace('\t', ' ').Replace('\n', ' '));
        }
        return text.ToString();
    }

    public static List<StyleLayer> ParseLayers(string text)
    {
        var layers = new List<StyleLayer>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0])) continue;
            var strength = double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 1.0;
            layers.Add(new StyleLayer(parts[0].Trim(), strength, parts.Length > 2 ? parts[2] : Path.GetFileName(parts[0])));
        }
        return layers;
    }

    private static void Bind(Microsoft.Data.Sqlite.SqliteCommand command, ImageStyle style)
    {
        command.Parameters.AddWithValue("$name", style.Name.Trim());
        command.Parameters.AddWithValue("$trigger", style.Trigger.Trim());
        command.Parameters.AddWithValue("$words", style.Words.Trim());
        command.Parameters.AddWithValue("$layers", FormatLayers(style.Layers));
        command.Parameters.AddWithValue("$created", style.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$updated", style.UpdatedAt.ToString("O"));
    }

    private static DateTime Date(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.MinValue;
}
