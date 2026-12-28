using System.Text.Json.Nodes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

/// <summary>A whole game made from one request of the phone (GameSeries), with a pretended image engine: everything comes, in order, the
/// computer stopped and started again after each piece. The phone's GameSeriesTest.kt builds the same request (series-job.json).</summary>
internal static class SeriesChecks
{
    private sealed class Engine : GameSeries.IEngine
    {
        public readonly List<string> Asked = new(), Drawn = new();
        public readonly List<int> Styles = new();
        public Func<string, bool> Fails = _ => false;

        public Task<string> AskAsync(string question, int length)
        {
            Asked.Add(question);
            if (Fails("ask")) throw new InvalidOperationException("panne");
            string List(int n, Func<int, string> one) => string.Join(",", Enumerable.Range(1, n).Select(one));
            if (length == LadderPrompts.NamesLength) return Task.FromResult("{\"named\":[]}");
            if (length == LadderPrompts.LotTitlesLength) return Task.FromResult("{\"titles\":[" + List(6, i => $"\"Titre {i}\"") + "]}");
            if (length == LadderPrompts.AnswerLength) return Task.FromResult("{\"currency\":\"Or\",\"tools\":[" + List(5, i => $"{{\"name\":\"Allié {Asked.Count}-{i}\",\"icon\":\"a lamp {i}\"}}") + "]}");
            return Task.FromResult("{\"stories\":[],\"stages\":[" + List(15, i => $"{{\"name\":\"Étape {i}\",\"picture\":\"A lighthouse number {i}\"}}") + "]}");
        }

        public Task<byte[]> PictureAsync(string prompt, int side, int storedSide, IReadOnlyList<JsonObject> styles)
        {
            if (Fails(prompt)) throw new InvalidOperationException("panne");
            Drawn.Add(prompt);
            Styles.Add(styles.Count);
            return Task.FromResult(new byte[] { 1, 2, 3 });
        }

        public Task<string> ZonesAsync(byte[] picture, string hint) => Task.FromResult("[[1,2,300,400]]");
    }

    private static JsonObject Job(string state, string subject = "Un phare", string theme = "") => new()
    {
        ["kind"] = "game", ["v"] = 1, ["at"] = "2026-12-28T10:00:00Z", ["game_at"] = "2026-12-28T10:00:00", ["state"] = state, ["current"] = true,
        ["subject"] = subject, ["tool_theme"] = theme, ["currency"] = "", ["round"] = 0,
        ["stages"] = new JsonArray(), ["shots"] = new JsonArray(), ["tools"] = new JsonArray(), ["styles"] = new JsonArray(),
    };

    // The computer is turned off after each piece: only the job and the state kept in the box remain.
    private static async Task<(GameSeries Series, List<string> Ids)> PlayAsync(JsonObject job, Engine engine)
    {
        var ids = new List<string>();
        JsonObject? kept = null;
        GameSeries series;
        var failed = 0;
        for (var i = 0; ; i++)
        {
            series = new GameSeries((JsonObject)JsonNode.Parse(job.ToJsonString())!, kept);
            if (series.Finished) return (series, ids);
            if (i > 300) throw new InvalidOperationException("never ends");
            try
            {
                if (await series.StepAsync(engine) is { } piece) ids.Add(piece.Id);
                failed = 0;
            }
            catch (InvalidOperationException ex) { if (++failed == 3) { series.GiveUp(ex.Message); failed = 0; } }
            kept = (JsonObject)JsonNode.Parse(series.State.ToJsonString())!;
        }
    }

    public static async Task RunAsync(Action<bool, string> check)
    {
        var engine = new Engine();
        var (series, ids) = await PlayAsync(Job(ConquestRun.New(3).ToJson()), engine);
        check(ids.SequenceEqual(["s1", "s5", "s8", "s12", "s15"]) && series.State["stages"]!.AsArray().Count == 15 && (int)series.State["left"]! == 0 && engine.Drawn[1].Contains("lighthouse number 5"),
            "series: a conquest is made to its last board from one request, whatever stops in between");

        engine = new Engine();
        (series, ids) = await PlayAsync(Job(ChessRun.New(3).ToJson()), engine);
        check(ids.Count == 5 && ids.ToHashSet().SetEquals(["s1", "s5", "s8", "s12", "s15"]), "series: the five pictures of a chess series");

        engine = new Engine();
        var sale = AuctionSale.New(7);
        (series, ids) = await PlayAsync(Job(sale.ToJson()), engine);
        check(ids.SequenceEqual(sale.Stages().Select(s => "s" + s)) && series.State["stages"]!.AsArray().Count(s => ((string)s!["enemies"]!).StartsWith("Titre")) == 6,
            "series: the six lots of a sale, in their order, with their titles");

        engine = new Engine();
        var run = RogueRun.New(0, 0, 5, [], DateTime.UtcNow);
        (series, ids) = await PlayAsync(Job(run.ToJson(), theme: "Des lampes"), engine);
        var icons = RogueMath.AllyTiers * LadderMath.TierSize;
        check(ids.Count == 45 + icons && ids.Distinct().Count() == ids.Count && ids[0] == "s102" && ids.Count(i => i[0] == 'i') == icons && (string)series.State["currency"]! == "Or"
              && series.State["pieces"]!.AsArray().All(p => ((string)p!["id"]!)[0] == 'i' || (string)p["zones"]! == "[[1,2,300,400]]"),
            $"series: a run of the 15 floors, its 30 enemies, their weak points and every ally ({ids.Count} pieces)");

        // Styles of the subject go with its pictures only.
        var styled = Job(run.ToJson(), "Mirabelle au phare", "Des lampes");
        ((JsonArray)styled["styles"]!).Add(new JsonObject { ["name"] = "Mirabelle", ["trigger"] = "mrbl", ["words"] = "warm light", ["layers"] = new JsonArray() });
        engine = new Engine();
        await PlayAsync(styled, engine);
        check(engine.Drawn.Zip(engine.Styles).All(d => (d.First.Contains("lighthouse") && d.First.Contains("mrbl") && d.First.Contains("warm light")) == (d.Second == 1)) && engine.Styles.Count(n => n == 1) == 15,
            "series: the subject's styles go with its 15 pictures, never with the enemies nor the allies");

        // One picture that never comes does not hold the others; no sentences, no pictures.
        engine = new Engine { Fails = p => p.Contains("number 8") };
        (series, ids) = await PlayAsync(Job(ConquestRun.New(3).ToJson()), engine);
        check(ids.SequenceEqual(["s1", "s5", "s12", "s15"]) && (string)series.State["failed"]! == "panne" && series.State["skipped"]!.AsArray().Count == 1, "series: a picture given up leaves the others");
        engine = new Engine { Fails = p => p == "ask" };
        (series, ids) = await PlayAsync(Job(ConquestRun.New(3).ToJson()), engine);
        check(ids.Count == 0 && series.Finished && (string)series.State["failed"]! == "panne", "series: without its sentences it ends and says why");

        // The phone's own request, and what the other device already had.
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "android"))) folder = folder.Parent;
        var phone = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(folder!.FullName, "android", "app", "src", "test", "resources", "ladder", "series-job.json")))!;
        engine = new Engine();
        (series, ids) = await PlayAsync(phone, engine);
        check(ids.SequenceEqual(["s8", "s12", "s15"]) && engine.Asked.Count == 0 && series.State["stages"]!.AsArray().Count == 0 && engine.Styles.SequenceEqual([1, 1, 1]),
            "series: the phone's request (series-job.json) is read; what it has is not made again");
        var here = new GameSeries(Job(ConquestRun.New(3).ToJson()), null);
        here.AlreadyThere(Enumerable.Range(1, 15).Select(i => new LadderStage { Position = i, Name = "n" + i, Picture = "p" + i }).ToList(), [1, 5, 8, 12]);
        check((int)here.State["left"]! == 1 && !here.Finished, "series: what this computer already made of the same game is not made twice");
    }
}
