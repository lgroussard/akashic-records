using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>A word to learn (from Samsung Notes, a book, the dictionary...). Same table on the phone (data/Learn.kt).</summary>
public sealed record LearnWord(int Id, string Word, string Definition, string? Example, string? Source, string CreatedAt, string UpdatedAt);

/// <summary>
/// The spaced-repetition state of one item in one game. Game: « mots », « cuisine », « observations », « vers ».
/// ItemKey must be the same on every device, so never a row id (ids differ per device): a word's, an observation's or
/// a poem's CreatedAt, a cooking term's own key. Due: the day it is next asked (yyyy-MM-dd), null = new.
/// </summary>
public sealed record LearnCard(int Id, string Game, string ItemKey, string? Due, double IntervalDays, double Ease, int Reps, int Lapses, string? LastSeen, string UpdatedAt);

/// <summary>The learning games' two synced tables (SchemaInitializer, Room v22 on the phone): words and review cards.</summary>
public sealed class LearnRepository
{
    private readonly SqliteConnectionFactory _factory;

    public LearnRepository(SqliteConnectionFactory factory) => _factory = factory;

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    public int AddWord(string word, string definition, string? example = null, string? source = null)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO LearnWord (Word, Definition, Example, Source, CreatedAt, UpdatedAt) VALUES ($w, $d, $e, $s, $now, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$w", word);
        cmd.Parameters.AddWithValue("$d", definition);
        cmd.Parameters.AddWithValue("$e", (object?)example ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$s", (object?)source ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", Now());
        return Convert.ToInt32((long)cmd.ExecuteScalar()!);
    }

    public void UpdateWord(int id, string word, string definition, string? example, string? source)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LearnWord SET Word = $w, Definition = $d, Example = $e, Source = $s, UpdatedAt = $now WHERE Id = $id";
        cmd.Parameters.AddWithValue("$w", word);
        cmd.Parameters.AddWithValue("$d", definition);
        cmd.Parameters.AddWithValue("$e", (object?)example ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$s", (object?)source ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Soft delete: to the « Corbeille Akashic » (« Mot »); its cards go with it at the purge.</summary>
    public void DeleteWord(int id) => new AkashicBin(_factory).Put("LearnWord", id);

    /// <summary>The words in use (not in the bin), alphabetical.</summary>
    public IReadOnlyList<LearnWord> GetWords()
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, Word, Definition, Example, Source, CreatedAt, UpdatedAt FROM LearnWord WHERE DeletedAt IS NULL ORDER BY Word COLLATE NOCASE";
        using var r = cmd.ExecuteReader();
        var list = new List<LearnWord>();
        while (r.Read())
            list.Add(new LearnWord(r.GetInt32(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.GetString(6)));
        return list;
    }

    private const string CardColumns = "Id, Game, ItemKey, Due, IntervalDays, Ease, Reps, Lapses, LastSeen, UpdatedAt";

    private static LearnCard ReadCard(SqliteDataReader r) => new(
        r.GetInt32(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetDouble(4), r.GetDouble(5),
        r.GetInt32(6), r.GetInt32(7), r.IsDBNull(8) ? null : r.GetString(8), r.GetString(9));

    public LearnCard? GetCard(string game, string itemKey)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {CardColumns} FROM LearnCard WHERE Game = $g AND ItemKey = $k";
        cmd.Parameters.AddWithValue("$g", game);
        cmd.Parameters.AddWithValue("$k", itemKey);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadCard(r) : null;
    }

    /// <summary>Writes <paramref name="card"/> as the state of its Game + ItemKey (updates that row, or adds one); UpdatedAt is now.</summary>
    public void UpsertCard(LearnCard card)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO LearnCard (Game, ItemKey, Due, IntervalDays, Ease, Reps, Lapses, LastSeen, UpdatedAt)
            VALUES ($g, $k, $due, $iv, $ease, $reps, $lapses, $seen, $now)
            ON CONFLICT (Game, ItemKey) DO UPDATE SET Due = excluded.Due, IntervalDays = excluded.IntervalDays, Ease = excluded.Ease,
                Reps = excluded.Reps, Lapses = excluded.Lapses, LastSeen = excluded.LastSeen, UpdatedAt = excluded.UpdatedAt
            """;
        cmd.Parameters.AddWithValue("$g", card.Game);
        cmd.Parameters.AddWithValue("$k", card.ItemKey);
        cmd.Parameters.AddWithValue("$due", (object?)card.Due ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$iv", card.IntervalDays);
        cmd.Parameters.AddWithValue("$ease", card.Ease);
        cmd.Parameters.AddWithValue("$reps", card.Reps);
        cmd.Parameters.AddWithValue("$lapses", card.Lapses);
        cmd.Parameters.AddWithValue("$seen", (object?)card.LastSeen ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.ExecuteNonQuery();
    }

    /// <summary>The cards of <paramref name="game"/> to ask on <paramref name="today"/> or before, new ones (no Due) last.</summary>
    public IReadOnlyList<LearnCard> DueCards(string game, DateTime today)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {CardColumns} FROM LearnCard WHERE Game = $g AND (Due IS NULL OR Due <= $today) ORDER BY Due IS NULL, Due, Id";
        cmd.Parameters.AddWithValue("$g", game);
        cmd.Parameters.AddWithValue("$today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var r = cmd.ExecuteReader();
        var list = new List<LearnCard>();
        while (r.Read()) list.Add(ReadCard(r));
        return list;
    }
}
