using System.Text.Json.Nodes;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// Everything a game of the phone needs, made from one request: its sentences, then every picture left, one piece per
/// <see cref="StepAsync"/>. The phone leaves the request and may close; the computer goes on alone (the App's BlindCompute, which
/// never holds the phone's data) and the phone files the pieces when it is opened again. The order is the games' own
/// (NextPicture, RoguePlan). Pure but for the <see cref="IEngine"/> it is given: nothing is read nor written here.
/// </summary>
/// <remarks>
/// <code>
/// job    {"kind":"game","v":1,"at","game_at","state": the game's State,"current","subject","tool_theme","currency","round",
///         "stages":[{"name","picture","enemies"}x15] or [],"shots":[stage already there, ...],
///         "tools":[{"index","name","icon","made"}],"styles":[{"name","trigger","words","layers":[{"box","key","strength"}]}]}
/// state  {"error":null,"at","finished","failed": message | null,"next": what comes next in plain French,"left": pieces left,
///         "stages": as above,"tiers":[{"tier","tools":[{"name","icon"}]}],"currency",
///         "pieces":[{"id":"s"+stage | "i"+tool index,"zones","name"}],"skipped":[ids given up]}
///         kept under the job's result name, written again after each piece: the work starts again from it
/// </code>
/// </remarks>
public sealed class GameSeries
{
    public interface IEngine
    {
        Task<string> AskAsync(string question, int length);
        /// <summary>A square picture (JPEG, `storedSide`), made with these styles of the job (their "layers").</summary>
        Task<byte[]> PictureAsync(string prompt, int side, int storedSide, IReadOnlyList<JsonObject> styles);
        /// <summary>The weak points of a picture, as LadderPrompts.CleanZones gives them.</summary>
        Task<string> ZonesAsync(byte[] picture, string hint);
    }

    public sealed record Piece(string Id, byte[] Jpeg);

    private enum Do { Nothing, Stages, Tier, Picture, Enemy, Icon }

    private readonly record struct Work(Do What, int Stage = 0, int Index = 0, string Label = "")
    {
        public string Id => What == Do.Icon ? "i" + Index : What is Do.Picture or Do.Enemy ? "s" + Stage : What.ToString();
    }

    private readonly JsonObject _job;
    private readonly List<(ImageStyle Style, JsonObject Json)> _styles = new();
    private readonly string _subject, _theme, _state;
    private readonly int _round;
    private readonly HashSet<int> _shots;
    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
    private readonly SortedDictionary<int, (string Name, string Icon, bool Made)> _tools = new();
    private List<(string Name, string Picture, string Enemies)> _stages;

    /// <summary>What was made so far, to be kept (sealed) after each step and given back to go on.</summary>
    public JsonObject State { get; }

    public bool Finished => (bool?)State["finished"] ?? false;

    /// <summary>When the player started it: the newest game goes first.</summary>
    public string At => (string?)_job["at"] ?? "";
    public string GameAt => (string?)_job["game_at"] ?? "";
    public int Round => _round;

    public GameSeries(JsonObject job, JsonObject? state)
    {
        _job = job;
        State = state ?? new JsonObject
        {
            ["error"] = null, ["finished"] = false, ["failed"] = null, ["stages"] = new JsonArray(), ["tiers"] = new JsonArray(),
            ["currency"] = "", ["pieces"] = new JsonArray(), ["skipped"] = new JsonArray(),
        };
        _state = Str(job, "state");
        _subject = Str(job, "subject");
        _theme = Str(job, "tool_theme");
        _round = (int?)job["round"] ?? 0;
        _stages = ReadStages(job["stages"]);
        if (_stages.Count < LadderMath.Stages) _stages = ReadStages(State["stages"]);
        _shots = List(job, "shots").Select(n => (int)n!).ToHashSet();
        foreach (var s in List(job, "styles").OfType<JsonObject>())
            _styles.Add((new ImageStyle { Name = Str(s, "name"), Trigger = Str(s, "trigger"), Words = Str(s, "words") }, s));
        foreach (var t in List(job, "tools").OfType<JsonObject>()) _tools[(int)t["index"]!] = (Str(t, "name"), Str(t, "icon"), (bool?)t["made"] ?? false);
        foreach (var t in List(State, "tiers").OfType<JsonObject>())
            AddTier((int)t["tier"]!, List(t, "tools").OfType<JsonObject>().Select(x => (Str(x, "name"), Str(x, "icon"))).ToList());
        foreach (var p in List(State, "pieces").OfType<JsonObject>()) Note(Str(p, "id"));
        foreach (var id in List(State, "skipped")) { _skipped.Add((string)id!); Note((string)id!); }
        Tell();
    }

    private static string Str(JsonObject o, string name) => (string?)o[name] ?? "";
    private static JsonArray List(JsonObject o, string name) => o[name] as JsonArray ?? new JsonArray();

    private static List<(string, string, string)> ReadStages(JsonNode? node) =>
        (node as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(s => (Str(s, "name"), Str(s, "picture"), Str(s, "enemies"))).ToList();

    private void AddTier(int tier, IReadOnlyList<(string Name, string Icon)> tools)
    {
        for (var i = 0; i < Math.Min(tools.Count, LadderMath.TierSize); i++) _tools.TryAdd(tier * LadderMath.TierSize + i, (tools[i].Name, tools[i].Icon, false));
    }

    private void Note(string id)
    {
        if (id.Length < 2 || !int.TryParse(id.AsSpan(1), out var n)) return;
        if (id[0] == 's') _shots.Add(n);
        else if (id[0] == 'i' && _tools.TryGetValue(n, out var t)) _tools[n] = t with { Made = true };
    }

    /// <summary>What this computer already has of the same game (opened on the same data): not made a second time.</summary>
    public void AlreadyThere(IReadOnlyList<LadderStage> stages, IEnumerable<int> shots)
    {
        if (_stages.Count < LadderMath.Stages && stages.Count >= LadderMath.Stages)
        {
            _stages = stages.OrderBy(s => s.Position).Select(s => (s.Name, s.Picture, s.Enemies)).ToList();
            WriteStages();
        }
        foreach (var s in shots) _shots.Add(s);
        Tell();
    }

    // ------------------------------------------------------------------ the plan

    private int Tiers(SortedDictionary<int, (string Name, string Icon, bool Made)> tools)
    {
        var n = 0;
        while (tools.ContainsKey(n)) n++;
        return n / LadderMath.TierSize;
    }

    private Work Next(HashSet<int> shots, SortedDictionary<int, (string Name, string Icon, bool Made)> tools, bool written)
    {
        (int Stage, string Label)? one = null;
        string all;
        if (ConquestRun.FromJson(_state) is { } conquest)
        {
            all = "Écriture des tableaux de la conquête";
            if (conquest.NextPicture(shots) is > 0 and var board) one = (ConquestRun.Stage(board), $"Image du tableau {board}");
        }
        else if (ChessRun.FromJson(_state) is { } chess)
        {
            all = "Écriture des images de la série";
            if (chess.NextPicture(shots, (bool?)_job["current"] ?? true) is > 0 and var level) one = (ChessRun.Stage(level), $"Image du niveau {level}");
        }
        else if (AuctionSale.FromJson(_state) is { } sale)
        {
            all = "Écriture du catalogue de la vente";
            if (sale.NextPicture(shots) is > 0 and var lot) one = (sale.Stage(lot), $"Image du lot {lot}");
        }
        else if (RogueRun.FromJson(_state) is { Over: false } run)
        {
            if (!written) return new Work(Do.Stages, Label: "Écriture des 15 étages de la run");
            var tiers = Tiers(tools);
            var tier = new Work(Do.Tier, Index: tiers, Label: tiers == 0 ? "Écriture des premiers alliés" : "Écriture d'une nouvelle série d'alliés");
            if (tiers < RoguePlan.TiersWanted(run)) return tier;
            var icon = tools.Where(t => !t.Value.Made).Select(t => (int?)t.Key).FirstOrDefault();
            var next = RoguePlan.Next(run, shots.Select(s => (s, true)).ToList(), icon is not null); // the zones are found with their picture
            switch (next.Kind)
            {
                case RoguePlan.Enemy: return new Work(Do.Enemy, LadderPrompts.EnemyStage(next.Floor, next.Index), next.Index, $"Ennemi de l'étage {next.Floor}") ;
                case RoguePlan.Stage: return new Work(Do.Picture, next.Floor, Label: $"Image de l'étage {next.Floor}");
                case RoguePlan.Icon: return new Work(Do.Icon, Index: icon!.Value, Label: $"Icône « {tools[icon.Value].Name} »");
            }
            // The allies the last floors will open: nobody may be there to ask for them later.
            return tiers < RogueMath.AllyTiers ? tier : new Work(Do.Nothing);
        }
        else return new Work(Do.Nothing);
        if (one is not { } o) return new Work(Do.Nothing);
        return written ? new Work(Do.Picture, o.Stage, Label: o.Label) : new Work(Do.Stages, Label: all);
    }

    private Work Next() => Next(_shots, _tools, _stages.Count >= LadderMath.Stages);

    // What comes next and how much is left, for the phone to say; the end when nothing is.
    private void Tell()
    {
        if (Finished) return;
        var (shots, tools, written) = (new HashSet<int>(_shots), new SortedDictionary<int, (string Name, string Icon, bool Made)>(_tools), _stages.Count >= LadderMath.Stages);
        var first = Next(shots, tools, written);
        var left = 0;
        for (var w = first; w.What != Do.Nothing; w = Next(shots, tools, written))
        {
            left++;
            if (w.What == Do.Stages) written = true;
            else if (w.What == Do.Tier) for (var i = 0; i < LadderMath.TierSize; i++) tools.TryAdd(w.Index * LadderMath.TierSize + i, ("", "", false));
            else if (w.What == Do.Icon) tools[w.Index] = tools[w.Index] with { Made = true };
            else shots.Add(w.Stage);
        }
        State["next"] = first.Label;
        State["left"] = left;
        State["finished"] = left == 0;
        State["at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    }

    // ------------------------------------------------------------------ the work

    /// <summary>Makes the next piece; null when it was text (kept in <see cref="State"/>) or when nothing is left. Throws when it failed:
    /// nothing changed, it can be tried again or given up (<see cref="GiveUp"/>).</summary>
    public async Task<Piece?> StepAsync(IEngine engine)
    {
        var work = Next();
        switch (work.What)
        {
            case Do.Nothing:
                Tell();
                return null;
            case Do.Stages:
            {
                var run = RogueRun.FromJson(_state);
                var twist = run?.Twist ?? ConquestRun.FromJson(_state)?.Twist ?? ChessRun.FromJson(_state)?.Twist ?? AuctionSale.FromJson(_state)?.Twist ?? 0;
                _stages = await WriteStagesAsync(engine.AskAsync, _subject, twist, _round, AuctionSale.FromJson(_state)?.Stages());
                WriteStages();
                Tell();
                return null;
            }
            case Do.Tier:
            {
                var wantCurrency = Str(_job, "currency").Length == 0 && Str(State, "currency").Length == 0;
                var question = LadderPrompts.ToolsQuestion(_theme, work.Index, _tools.Values.Select(t => t.Name).ToList(), wantCurrency);
                var parsed = LadderPrompts.ParseTools(await engine.AskAsync(question, LadderPrompts.AnswerLength))
                             ?? LadderPrompts.ParseTools(await engine.AskAsync(question + Again, LadderPrompts.AnswerLength))
                             ?? throw new InvalidOperationException("les alliés reçus étaient illisibles.");
                var tools = parsed.Tools.Take(LadderMath.TierSize).ToList();
                if (tools.Count < LadderMath.TierSize) throw new InvalidOperationException("il manque des alliés.");
                AddTier(work.Index, tools);
                List(State, "tiers").Add(new JsonObject
                {
                    ["tier"] = work.Index,
                    ["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["icon"] = t.Icon }).ToArray()),
                });
                if (wantCurrency) State["currency"] = parsed.Currency;
                Tell();
                return null;
            }
        }
        byte[] jpeg;
        var about = new JsonObject { ["id"] = work.Id };
        if (work.What == Do.Icon)
        {
            var (name, icon, _) = _tools[work.Index];
            jpeg = await PictureAsync(engine, Named(LadderPrompts.IconPrompt(new LadderTool { Name = name, Icon = icon }), _theme), LadderPrompts.IconSide, LadderPrompts.IconStoredSide);
            about["name"] = name;
        }
        else
        {
            var run = RogueRun.FromJson(_state);
            var side = work.What == Do.Enemy ? LadderPrompts.EnemySide : LadderPrompts.PictureSide;
            // Nothing of the player's subject (nor its styles) goes into an enemy.
            var prompt = work.What == Do.Enemy
                ? LadderPrompts.EnemyPrompt(LadderPrompts.Enemies(_stages[(work.Stage - 100) / 2 - 1].Enemies)[work.Index].Look)
                : Named(LadderPrompts.RunPicturePrompt(_stages[work.Stage - 1].Picture,
                    run is not null ? _round : ConquestRun.FromJson(_state)?.Twist ?? ChessRun.FromJson(_state)?.Twist ?? AuctionSale.FromJson(_state)?.Twist ?? 0, work.Stage,
                    StyleMatch.Called(LadderCriteria.Named(_subject), _styles.Select(s => s.Style)).Count > 0), LadderCriteria.Named(_subject));
            jpeg = await PictureAsync(engine, prompt, side, side);
            if (run is not null) about["zones"] = await engine.ZonesAsync(jpeg, run.Hint);
        }
        List(State, "pieces").Add(about);
        Note(work.Id);
        Tell();
        return new Piece(work.Id, jpeg);
    }

    /// <summary>The next piece failed too often: a picture is left out (the rest goes on), without its sentences the series ends.
    /// The phone asks again for what is missing.</summary>
    public void GiveUp(string why)
    {
        var work = Next();
        State["failed"] = why;
        if (work.What is Do.Picture or Do.Enemy or Do.Icon)
        {
            _skipped.Add(work.Id);
            List(State, "skipped").Add(work.Id);
            Note(work.Id);
            Tell();
        }
        else
        {
            State["finished"] = true;
            State["at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        }
    }

    private void WriteStages() => State["stages"] = new JsonArray(_stages.Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["picture"] = s.Picture, ["enemies"] = s.Enemies }).ToArray());

    // As LadderWorker.Named, then the styles the sentence calls (as ComfyUi does with those of an open data root).
    private string Named(string prompt, string source)
    {
        var all = _styles.Select(s => s.Style).ToList();
        var missing = StyleMatch.Called(source, all).Where(s => StyleMatch.Called(prompt, [s]).Count == 0).Select(s => s.Name.Trim()).ToList();
        return missing.Count == 0 ? prompt : prompt.TrimEnd().TrimEnd('.') + ". " + string.Join(", ", missing) + ".";
    }

    private Task<byte[]> PictureAsync(IEngine engine, string prompt, int side, int storedSide)
    {
        var called = StyleMatch.Called(prompt, _styles.Select(s => s.Style));
        return engine.PictureAsync(called.Count == 0 ? prompt : StyleMatch.Rewrite(prompt, called), side, storedSide, _styles.Where(s => called.Contains(s.Style)).Select(s => s.Json).ToList());
    }

    // ------------------------------------------------------------------ the sentences, shared with the PC's own games

    private const string Again = "\nReply with one valid JSON object only, nothing before or after it.";

    /// <summary>Titles for pictures that have none of their own ("" for one still without), null when the AI's answer cannot be read twice.</summary>
    public static async Task<List<string>?> WriteTitlesAsync(Func<string, int, Task<string>> ask, string text, IReadOnlyList<string> pictures, bool? someone = null)
    {
        // A thing has no trade: another question.
        if (LadderCriteria.People(text).Count > 0) someone = true;
        someone ??= LadderPrompts.HasSomeone(await ask(LadderPrompts.SomeoneQuestion(text), LadderPrompts.SomeoneLength));
        var question = LadderPrompts.TitlesQuestion(text, pictures, someone ?? true);
        return LadderPrompts.ParseTitles(await ask(question, LadderPrompts.TitlesLength), pictures.Count, text)
               ?? LadderPrompts.ParseTitles(await ask(question + Again, LadderPrompts.TitlesLength), pictures.Count, text);
    }

    /// <summary>The 15 sentences of a game. A story (first this, then that…) gets its steps spread over the 15 floors; anything else, the
    /// usual stages. `lots` (a sale): the lots' titles then hint at their pictures (the auctioneer's own stay when unreadable).</summary>
    public static async Task<List<(string Name, string Picture, string Enemies)>> WriteStagesAsync(Func<string, int, Task<string>> ask, string text, int twist, int round, int[]? lots)
    {
        async Task<T?> Read<T>(string question, Func<string, T?> parse, int length) where T : class =>
            parse(await ask(question, length)) ?? parse(await ask(question + Again, length));
        var subject = text;
        // Small questions first, each on its own: who is named, else whether there is anybody, then what never changes.
        bool? someone = null;
        if (LadderCriteria.People(subject).Count == 0) subject = LadderPrompts.WithNamed(subject, await ask(LadderPrompts.NamesQuestion(subject), LadderPrompts.NamesLength));
        if (LadderCriteria.People(subject).Count == 0) someone = LadderPrompts.HasSomeone(await ask(LadderPrompts.SomeoneQuestion(subject), LadderPrompts.SomeoneLength));
        if (LadderCriteria.FixedOf(subject).Length > 0) subject = LadderPrompts.WithFixedSaid(subject, await ask(LadderPrompts.FixedQuestion(subject), LadderPrompts.FixedLength));
        var story = await Read(LadderPrompts.StoryQuestion(text), a => LadderPrompts.ParseStory(a, round), LadderPrompts.RunAnswerLength)
                    ?? throw new InvalidOperationException("l'histoire reçue était illisible, nouvel essai dans une minute.");
        var question = story.Steps.Count >= 2 ? LadderPrompts.StoryStagesQuestion(subject, story, twist, someone) : LadderPrompts.RunStagesQuestion(subject, twist, someone);
        var parsed = await Read(question, a => LadderPrompts.ParseRunStages(a, twist, round, subject), LadderPrompts.RunAnswerLength)
                     ?? throw new InvalidOperationException("les étages reçus étaient illisibles, nouvel essai dans une minute.");
        // The names given along with the sentences are poor (« La femme en rotation »): the titles are asked on their own.
        if (await WriteTitlesAsync(ask, subject, parsed.Select(s => s.Picture).ToList(), someone) is { } names)
            for (var i = 0; i < parsed.Count; i++)
                if (names[i].Length > 0) parsed[i] = parsed[i] with { Name = names[i] };
        if (lots is not null && await Read(LadderPrompts.LotTitlesQuestion(subject, lots.Select(s => parsed[s - 1].Picture).ToList()), a => LadderPrompts.ParseLotTitles(a, lots.Length), LadderPrompts.LotTitlesLength) is { } titles)
            parsed = LadderPrompts.WithLotTitles(parsed, lots, titles);
        return parsed;
    }
}
