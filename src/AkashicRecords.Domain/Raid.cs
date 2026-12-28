using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// A break-in at a collector's (docs/encheres/RULES.md): they hold pictures of a special sale the player did not get. The house and
/// its rules are the chess's (<see cref="Heist"/>); this is a game's saved state (LadderGame.State as JSON), its moves replayed when
/// read. Pure; the phone's Raid.kt is the same.
/// </summary>
public sealed class Raid
{
    public const string Kind = "raid";
    public const string Mark = GameState.Start + Kind + "\"";
    /// <summary>The most pictures in one house: the best ones.</summary>
    public const int Most = 4;

    public int Who { get; private init; }
    public Heist House { get; private init; } = null!;
    /// <summary>The picture of each loot.</summary>
    public List<string> Paths { get; } = new();
    /// <summary>Its end was seen.</summary>
    public bool Closed { get; private set; }

    /// <summary>What there is to take at a collector's, the best first.</summary>
    public static List<AuctionSale.HeldPicture> Loot(IEnumerable<AuctionSale.HeldPicture> held, int who) =>
        held.Where(h => h.Who == who).OrderByDescending(h => HomeBase.RankIndex(h.Rank)).ThenBy(h => h.Path, StringComparer.Ordinal).Take(Most).ToList();

    /// <summary>The house is as hard as its best picture; the tools are paid at each try.</summary>
    public static int Level(IReadOnlyList<AuctionSale.HeldPicture> loot) => HomeBase.RankIndex(loot[0].Rank) + 1;
    public static int Price(int level) => 30 * level;

    /// <summary>Into a house, `loot` not empty.</summary>
    public static Raid New(ulong seed, IReadOnlyList<AuctionSale.HeldPicture> loot)
    {
        var raid = new Raid { Who = loot[0].Who, House = new Heist(Level(loot), seed & 0x1FFFFFFFFFFFFF, loot.Select(l => HomeBase.RankIndex(l.Rank) + 1).ToList()) };
        raid.Paths.AddRange(loot.Select(l => l.Path));
        return raid;
    }

    public void Close() => Closed |= House.Over;

    private int Progress => House.Turn * 2 + (House.Out ? 1 : 0) + (Closed ? 100000 : 0);
    /// <summary>The further copy of two devices is the one kept.</summary>
    public static bool IsAhead(Raid a, Raid b) => a.House.Seed == b.House.Seed && a.Progress > b.Progress;

    public string ToJson()
    {
        static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        static string S(string v) => System.Text.Json.JsonSerializer.Serialize(v);
        return Mark + ",\"v\":1,\"who\":" + N(Who) + ",\"house\":[" + N(House.Level) + "," + N((long)House.Seed) + "," + N(House.Out ? 1 : 0)
               + "],\"loot\":[" + string.Join(",", House.Loot.Select(l => N(l))) + "],\"steps\":" + S(string.Concat(House.Moves)) + ",\"paths\":[" + string.Join(",", Paths.Select(S))
               + "],\"closed\":" + N(Closed ? 1 : 0) + ",\"coins\":" + N(-Price(House.Level)) + ",\"won\":[],\"found\":["
               + string.Join(",", House.Out ? House.Taken.Select(i => S(Paths[i])) : []) + "]}"; // what every game says (GameState)
    }

    public static Raid? FromJson(string? json)
    {
        if (json is null || !json.StartsWith(Mark, StringComparison.Ordinal)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            var house = r.GetProperty("house");
            var raid = new Raid
            {
                Who = Math.Clamp(r.GetProperty("who").GetInt32(), 0, AuctionSale.Rivals - 1), Closed = r.GetProperty("closed").GetInt32() != 0,
                House = new Heist(house[0].GetInt32(), (ulong)house[1].GetInt64(), r.GetProperty("loot").EnumerateArray().Select(l => l.GetInt32()).ToList()),
            };
            raid.Paths.AddRange(r.GetProperty("paths").EnumerateArray().Select(p => p.GetString() ?? ""));
            foreach (var step in r.GetProperty("steps").GetString() ?? "") raid.House.Move(step - '0');
            if (house[2].GetInt32() != 0) raid.House.Leave();
            return raid.Paths.Count == raid.House.Loot.Length ? raid : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException) { return null; }
    }
}

/// <summary>A picture bought back from a collector: one game of its own kind for each, never changed afterwards (as AuctionResale).</summary>
public static class AuctionRansom
{
    public const string Kind = "ransom";

    /// <summary>Half as much again as the chess ask.</summary>
    public static int Price(string rank) => ChessRun.RansomPrice(rank) * 3 / 2;

    public static string ToJson(string imagePath, int coins) =>
        GameState.Start + Kind + "\",\"coins\":" + (-coins).ToString(CultureInfo.InvariantCulture) + ",\"won\":[],\"found\":[" + System.Text.Json.JsonSerializer.Serialize(imagePath) + "]}";
}
