using System.Text.Json;

namespace AkashicRecords.Domain;

/// <summary>
/// What the games beside the 15 floors have in common. Each keeps its state in LadderGame.State as JSON that starts with
/// {"kind":"name", then says for everyone, beside its own fields:
///   "coins": what this game brought to the common purse (negative: spent there);
///   "won":   the stages (1..15, LadderShot.Stage) whose picture was won;
///   "found": pictures (LadderShot.ImagePath) of other games never won there, bought in this one: they are in the collection;
///   "gone":  pictures (LadderShot.ImagePath) this game took out of the collection (sold, stolen); taken off the list, they
///            are back.
/// The purse and the collection are always counted from every game, never stored apart, so two devices agree. The phone's
/// GameState.kt is the same.
/// </summary>
public static class GameState
{
    public const string Start = "{\"kind\":\"";

    /// <summary>« conquest »…, or "" for the 15 floors and older games.</summary>
    public static string Kind(string? json)
    {
        if (json is null || !json.StartsWith(Start, StringComparison.Ordinal)) return "";
        var end = json.IndexOf('"', Start.Length);
        return end < 0 ? "" : json[Start.Length..end];
    }

    public static int Coins(string? json) => Read(json, r => r.TryGetProperty("coins", out var c) ? c.GetInt32() : 0, 0);

    public static List<int> Won(string? json) => Read(json, r => r.TryGetProperty("won", out var w) ? w.EnumerateArray().Select(e => e.GetInt32()).ToList() : [], []);

    public static List<string> Gone(string? json) => Read(json, r => r.TryGetProperty("gone", out var g) ? g.EnumerateArray().Select(e => e.GetString() ?? "").ToList() : [], []);

    public static List<string> Found(string? json) => Read(json, r => r.TryGetProperty("found", out var f) ? f.EnumerateArray().Select(e => e.GetString() ?? "").ToList() : [], []);

    private static T Read<T>(string? json, Func<JsonElement, T> read, T none)
    {
        if (Kind(json).Length == 0) return none;
        try
        {
            using var doc = JsonDocument.Parse(json!);
            return read(doc.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return none; }
    }
}

/// <summary>A picture of the common collection: the game it was won in, and its rank (D, C, B, A, S).</summary>
public sealed record CollectedPicture(LadderGame Game, LadderShot Shot, string Rank);
