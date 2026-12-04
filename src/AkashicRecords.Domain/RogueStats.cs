using System.Globalization;
using System.Text.Json;

namespace AkashicRecords.Domain;

/// <summary>
/// A run's statistics, for balancing: per floor (rows 1..15) a row of <see cref="Fields"/> numbers. Counters (time,
/// damage by source, damage taken, healing, gold, kills, clicks…) are added by <see cref="RogueFight"/> and
/// <see cref="RogueRun.FarmKill"/>; the build columns (from ClickLv on) are set at the end of each fight
/// (<see cref="RogueRun.Snap"/>). Finished runs are kept as <see cref="Summary"/> in <see cref="RogueRun.History"/>
/// (the last HistoryMax). Saved with the run (keys "stats", "history"), so a phone's play counts too.
/// Pure; ported line for line to Kotlin (android .../ladder/RogueStats.kt).
/// </summary>
public static class RogueStats
{
    public const int Time = 0, FarmTime = 1, ClickDmg = 2, CritDmg = 3, AutoDmg = 4, AllyDmg = 5, OtherDmg = 6, Taken = 7,
        Blocked = 8, Healed = 9, Gold = 10, Kills = 11, FarmKills = 12, Clicks = 13, AutoClicks = 14, Crits = 15, Skills = 16,
        Revived = 17,
        // the build at the end of the floor's last fight (set, not added)
        ClickLv = 18, CritLv = 19, LifeLv = 20, AutoLv = 21, AllyDps = 22, MaxLife = 23, ClickValue = 24, Menace = 25,
        PassiveCount = 26, LegendCount = 27;
    public const int Fields = 28, HistoryMax = 20;

    /// <summary>The columns' names, as exported. CritDmg is part of ClickDmg + AutoDmg (the crits among them);
    /// OtherDmg = passives, skills and anything else that hurts the enemy.</summary>
    public static readonly string[] Names =
    [
        "time", "farmTime", "clickDmg", "critDmg", "autoDmg", "allyDmg", "otherDmg", "taken", "blocked", "healed", "gold",
        "kills", "farmKills", "clicks", "autoClicks", "crits", "skills", "revived",
        "clickLv", "critLv", "lifeLv", "autoLv", "allyDps", "maxLife", "clickValue", "menace", "passives", "legends",
    ];

    public static double[][] Empty()
    {
        var rows = new double[RogueMath.Floors + 1][];
        for (var i = 0; i < rows.Length; i++) rows[i] = new double[Fields];
        return rows;
    }

    private static string N(double d) => double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "0";

    /// <summary>Rows 1.. up to the last one holding anything (row 0 is never used), as a JSON array of arrays.</summary>
    public static string Write(double[][] rows)
    {
        var last = 0;
        for (var i = 1; i < rows.Length; i++) if (rows[i].Any(v => v != 0)) last = i;
        var parts = new List<string>();
        for (var i = 1; i <= last; i++) parts.Add("[" + string.Join(",", rows[i].Select(N)) + "]");
        return "[" + string.Join(",", parts) + "]";
    }

    public static double[][] Read(JsonElement e)
    {
        var rows = Empty();
        if (e.ValueKind != JsonValueKind.Array) return rows;
        var i = 1;
        foreach (var row in e.EnumerateArray())
        {
            if (i > RogueMath.Floors) break;
            if (row.ValueKind == JsonValueKind.Array)
            {
                var j = 0;
                foreach (var v in row.EnumerateArray())
                {
                    if (j >= Fields) break;
                    rows[i][j++] = v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                }
            }
            i++;
        }
        return rows;
    }

    /// <summary>A finished run: where it ended, its build, its statistics.</summary>
    public sealed record Summary(int Run, int Palier, int Floor, bool Won, int[] Passives, int[] Legends, int[] Skills, int[] Owned, double[][] Stats)
    {
        public string ToJson()
        {
            static string A(IEnumerable<int> a) => "[" + string.Join(",", a.Select(x => x.ToString(CultureInfo.InvariantCulture))) + "]";
            return "{\"run\":" + Run.ToString(CultureInfo.InvariantCulture) + ",\"palier\":" + Palier.ToString(CultureInfo.InvariantCulture)
                + ",\"floor\":" + Floor.ToString(CultureInfo.InvariantCulture) + ",\"won\":" + (Won ? "1" : "0")
                + ",\"passives\":" + A(Passives) + ",\"legends\":" + A(Legends) + ",\"skills\":" + A(Skills) + ",\"owned\":" + A(Owned)
                + ",\"stats\":" + Write(Stats) + "}";
        }

        public static Summary? Read(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            int I(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;
            int[] A(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? (int)x.GetDouble() : 0).ToArray() : [];
            return new Summary(I("run"), I("palier"), I("floor"), I("won") != 0, A("passives"), A("legends"), A("skills"), A("owned"),
                e.TryGetProperty("stats", out var s) ? RogueStats.Read(s) : Empty());
        }
    }
}
