using AkashicRecords.Domain;

/// <summary>The place the player chooses for a game's pictures (LadderCriteria.PlaceOf): kept in the subject, asked of the AI, said by the
/// code in every picture. The phone's questions are compared with the ones written here (ladder/lieu-pc.txt, ECRIRE_LIEU_PC=1 writes it).</summary>
internal static class PlaceChecks
{
    public static void Run(Action<bool, string> check)
    {
        const string where = "un \"vieux\" phare,\nmurs → ronds";
        var bare = LadderCriteria.Join("une gardienne", [("a", "b")], "35 ans");
        var text = LadderCriteria.WithPlace(bare, where);
        check(LadderCriteria.PlaceOf(text) == "un \"vieux\" phare, murs - ronds" && LadderCriteria.PlaceOf(bare) == "" && LadderCriteria.WithPlace(text, " ") == bare && LadderCriteria.WithPlace(text, where) == text
              && LadderCriteria.Split(text) is { Subject: "une gardienne", Criteria.Count: 1 } && LadderCriteria.People(text).Count == 1 && LadderCriteria.Line(text).StartsWith("une gardienne · lieu : un \"vieux\" phare, murs - ronds · 35 ans", StringComparison.Ordinal)
              && !LadderCriteria.Named(text).Contains("phare") && LadderCriteria.PlaceOf(MuseumPeople.WithCharacter(text, "Tracer d'Overwatch")) == LadderCriteria.PlaceOf(text)
              && LadderCriteria.PlaceOf(LadderPrompts.WithNamed(LadderCriteria.WithPlace("Tracer au repos", "un phare"), "{\"names\":[\"Tracer from Overwatch\"]}")) == "un phare",
            "place: kept in the subject and read back, never taken for the sentence nor for a style");

        var story = new LadderPrompts.RunStory("a quiet bar", ["one", "two.", "three"]);
        var asked = Enumerable.Range(0, LadderPrompts.Twists.Length).Select(t => LadderPrompts.RunStagesQuestion(text, t)).ToList();
        var told = LadderPrompts.StoryStagesQuestion(text, story, 5);
        check(LadderPrompts.Moods.Length == LadderPrompts.Twists.Length && asked.Append(told).All(q => q.Contains("ONE place") && q.Contains("{\"place\":\"...\",") && !q.Contains("grandiose one at") && !q.Contains("immense place") && !q.Contains("no two alike; each floor's picture happens in its own place"))
              && asked.All(q => !q.Contains("twist")) && !LadderPrompts.RunStagesQuestion(bare, 0).Contains("ONE place") && LadderPrompts.RunStagesQuestion(bare, 12).Contains("in a desert"),
            "place: the question keeps to it, the twist is not told to the AI; without one nothing changes");

        var stages = "\"stages\":[" + string.Join(",", Enumerable.Range(1, 15).Select(i => $"{{\"name\":\"N{i}\",\"picture\":\"Thing {i}.\"}}")) + "]}";
        var simple = LadderCriteria.WithPlace("x", "un phare");
        var english = LadderPrompts.ParseRunStages("{\"place\":\"an old lighthouse.\",\"scene\":\"a photo\"," + stages, 0, 0, simple)!;
        var own = LadderPrompts.ParseRunStages("{" + stages, 0, 0, simple)!;
        check(english[0].Picture == "Thing 1. Place: an old lighthouse, " + LadderPrompts.Moods[0] + ". Look: a photo" && english.All(s => s.Picture.Contains(". Place: an old lighthouse")) && own[14].Picture == "Thing 15. Place: un phare, " + LadderPrompts.Moods[0]
              && !LadderPrompts.ParseRunStages("{\"place\":\"a beach\"," + stages, 0, 0, "x")![0].Picture.Contains("beach") && !LadderPrompts.LotTitlesQuestion(simple, [english[0].Picture]).Contains("lighthouse"),
            "place: said in every picture, in the player's own words when the AI forgot it, never in a lot's title");

        const string trunk = "le \"tronc\",\nson écorce → brune";
        var tree = LadderCriteria.WithFixed(LadderCriteria.WithPlace(LadderCriteria.Join("un arbre", [("peu de feuilles", "très feuillu")]), "un pré"), trunk);
        check(LadderCriteria.FixedOf(tree) == "le \"tronc\", son écorce - brune" && LadderCriteria.PlaceOf(tree) == "un pré" && LadderCriteria.WithFixed(tree, trunk) == tree && LadderCriteria.FixedOf(LadderCriteria.WithFixed(tree, "")) == ""
              && LadderCriteria.Split(tree) is { Subject: "un arbre", Criteria.Count: 1 } && LadderCriteria.Line(tree) == "un arbre · lieu : un pré · ne change pas : le \"tronc\", son écorce - brune · peu de feuilles → très feuillu" && !LadderCriteria.Named(tree).Contains("tronc")
              && LadderCriteria.WithSame("x", tree) == LadderCriteria.WithFixed(LadderCriteria.WithPlace("x", "un pré"), trunk) && LadderCriteria.FixedOf(MuseumPeople.WithCharacter(tree, "Tracer d'Overwatch")) == LadderCriteria.FixedOf(tree)
              && LadderCriteria.FixedOf(LadderPrompts.WithNamed(LadderCriteria.WithFixed("Tracer au repos", "ses gants"), "{\"names\":[\"Tracer from Overwatch\"]}")) == "ses gants",
            "never changes: kept in the subject and read back, never taken for the sentence nor for a style");
        var evolves = "\"evolution\":[{\"start\":\"s1\",\"faint\":\"s2\",\"halfway\":\"s3\",\"closer\":\"s4\",\"almost\":\"s5\",\"end\":\"s6\"}],";
        var grown = LadderPrompts.ParseRunStages("{\"place\":\"a meadow\"," + evolves + stages, 0, 0, LadderPrompts.WithFixedSaid(tree, "{\"fixed\":\"a dark brown trunk.\"}"))!;
        check(LadderPrompts.RunStagesQuestion(tree, 0) is var askedTree && !askedTree.Contains("tronc") && LadderPrompts.FixedQuestion(tree) is var askedFixed && askedFixed.Contains("le 'tronc', son écorce - brune") && askedFixed.Contains("still evolves") && !askedTree.Contains("Floor 1: ") && LadderPrompts.RunStagesQuestion(text, 0).Contains("Floor 1: " + LadderPrompts.PostureOf(0, 1)) && LadderPrompts.WithFixedSaid(tree, "rien") == tree
              && grown[0].Picture == "Thing 1. s1. Exact details: a dark brown trunk. Place: a meadow, " + LadderPrompts.Moods[0] && grown.All(s => s.Picture.Contains("Exact details: a dark brown trunk")) && grown[14].Picture.Contains("s6")
              && LadderPrompts.ParseRunStages("{" + evolves + stages, 0, 0, tree)![4].Picture.Contains("Exact details: le 'tronc', son écorce - brune")
              && !LadderPrompts.TitlesQuestion(tree, [grown[0].Picture]).Contains("trunk") && LadderPrompts.TitlesQuestion(tree, [grown[0].Picture]).Contains("1. Thing 1. s1\n"),
            "never changes: worded once and said in every picture, in the player's own words when the AI forgot it, never in a title");

        check(LadderPrompts.HasSomeone("{\"names\":[],\"someone\":true}") == true && LadderPrompts.HasSomeone("{\"names\":[],\"someone\":false}") == false && LadderPrompts.HasSomeone("{\"names\":[]}") is null && LadderPrompts.HasSomeone("rien") is null
              && LadderPrompts.RunStagesQuestion("une sorcière", 3, true).Contains("Floor 2: " + LadderPrompts.PostureOf(3, 2)) && LadderPrompts.RunStagesQuestion(tree, 0, false) is var lone && lone.Contains("Nobody is added beside it") && !lone.Contains("witch") && !lone.Contains("Floor 1: "),
            "postures: a plan when someone is in the sentence, nobody in the pictures of a thing");

        var plain = "One grown adult, x. Scene: Thing. Look: " + LadderPrompts.PlainLook;
        var shots = Enumerable.Range(1, 15).Select(s => LadderPrompts.RunPicturePrompt(plain, 3, s)).ToList();
        check(shots.All(p => p.StartsWith("Ordinary unposed phone photo, ", StringComparison.Ordinal) && p.Contains("face") && !p.Contains("epic") && !p.Contains(LadderPrompts.PlainLook)) && LadderPrompts.RunPicturePrompt(plain + ".", 3, 2) == shots[1]
              && LadderPrompts.RunPicturePrompt(plain, 3, 15, true).Contains("epic") && LadderPrompts.RunPicturePrompt("Thing. Look: oil painting", 3, 15) is var painted && painted.Contains("epic") && painted.Contains("oil painting") && !painted.Contains("phone"),
            "look: an everyday phone photo unless the player names a style");

        var titles = Titles.Select(n => LadderPrompts.StageName(n, simple)).ToList();
        check(titles.SequenceEqual(["X", "X", "X", "Le trône", "La tour", "La Danse", "La taverne", "X", "Premier pas", "Le vieux palier", "Danse sur l'étagère", "X"])
              && LadderPrompts.StageName("4e étage", LadderCriteria.Join("en colère", [], LadderCriteria.PersonOf([], "", "Tracer d'Overwatch"))) == "Tracer d'Overwatch"
              && LadderPrompts.ParseRunStages("{" + stages.Replace("\"N3\"", "\"Troisième étage : la cour\""), 0, 0, simple)![2].Name == "La cour" && asked.Append(told).All(q => q.Contains("never the words étage")),
            "titles: never the floor's number, in new pictures and in the ones read back");

        var named = LadderCriteria.Join("en colère", [], LadderCriteria.PersonOf([], "", "Tracer d'Overwatch"));
        var asks = new List<string>();
        Task<string> Answer(string q, int length)
        {
            asks.Add(q);
            return Task.FromResult(q.Contains("images d'une même série") ? "{\"1\":{\"role\":\"serveuse\",\"lieu\":\"le quai\",\"titre\":\"La serveuse sur le quai.\"},\"2\":{\"titre\":\"Concentration\"}}" : q.Contains("STORY") ? "{\"stories\":[]}" : "{" + stages.Replace("\"N3\"", "\"Première course\"").Replace("\"N4\"", "\"4e étage\"").Replace("\"N", "\"Sur le quai "));
        }
        var written = AkashicRecords.Infrastructure.Persistence.GameSeries.WriteStagesAsync(Answer, named, 0, 0, null).GetAwaiter().GetResult();
        check(LadderPrompts.NeedsTitle("3e étage", named) && LadderPrompts.NeedsTitle("Tracer d'Overwatch", named) && !LadderPrompts.NeedsTitle("3e étage : un thé dans la cour", named)
              && Vague.All(n => LadderPrompts.NeedsTitle(n, named)) && Placed.All(n => !LadderPrompts.NeedsTitle(n, named)) && LadderPrompts.TitlesQuestion(text, ["A"]).Contains("Toutes se passent ici : « un 'vieux' phare, murs - ronds »")
              && written[0].Name == "La serveuse sur le quai" && written[1].Name == "Sur le quai 2" && written[3].Name == "Tracer d'Overwatch" && asks.Count(q => q.Contains("images d'une même série")) == 1
              && asks[^1].Contains("1. Thing 1.") && asks[^1].Contains("15. Thing 15.") && LadderPrompts.ParseTitles("{\"2\":\"3e étage\"}", 2, named) is null
              && LadderPrompts.ParseTitles("{\"1\":\"Sur un toit\",\"2\":\"Première course\",\"3\":\"Sous un pont\",\"4\":\"sur un toit\"}", 4, named)!.SequenceEqual(["Sur un toit", "", "Sous un pont", ""])
              && LadderPrompts.ParseTitles("{\"1\":\"Une très longue halte devant la cathédrale, lanternes en constellation\"}", 1, named)![0] == "Une très longue halte devant la cathédrale"
              && LadderPrompts.ParseTitles("{\"1\":\"À genoux devant la cathédrale cosmique avec des lanternes en suspension\"}", 1, named)![0] == "À genoux devant la cathédrale cosmique avec des lanternes",
            "titles: a picture whose title says no place (a floor's number, a mood) gets one written from its sentence");

        var lines = new[] { text, asked[0], asked[12], LadderPrompts.RunStagesQuestion(simple, 5), told, LadderCriteria.Line(text), english[3].Picture, string.Join("|", LadderPrompts.Moods), string.Join("|", Titles), string.Join("|", titles),
            tree, LadderPrompts.FixedQuestion(tree), LadderPrompts.SomeoneQuestion("un \"arbre\""), LadderPrompts.RunStagesQuestion(tree, 3), LadderPrompts.StoryStagesQuestion(tree, story, 9), LadderCriteria.Line(tree), grown[7].Picture, string.Join("|", shots), LadderPrompts.RunStagesQuestion("une sorcière", 3, true), LadderPrompts.RunStagesQuestion(tree, 3, false), LadderPrompts.StoryStagesQuestion("une sorcière", story, 9, true), string.Join("|", Enumerable.Range(0, 16).SelectMany(t => Enumerable.Range(1, 15).Select(s => LadderPrompts.PostureOf(t, s)))) }.Select(l => System.Text.Json.JsonSerializer.Serialize(l, Plain)).ToList();
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "android", "app"))) root = Path.GetDirectoryName(root);
        var file = root is null ? "" : Path.Combine(root, "android", "app", "src", "test", "resources", "ladder", "lieu-pc.txt");
        if (file.Length > 0 && Environment.GetEnvironmentVariable("ECRIRE_LIEU_PC") == "1") File.WriteAllText(file, string.Join("\n", lines) + "\n");
        check(File.Exists(file) && File.ReadAllLines(file).SequenceEqual(lines), "place: the phone's test file holds these questions");
        Rogue(check, file.Length == 0 ? "" : Path.Combine(Path.GetDirectoryName(file)!, "rogue-pc.txt"), stages);
    }

    // The questions and prompts of the phone's other test file (RogueTest.kt): its lines J to O.
    private static void Rogue(Action<bool, string> check, string file, string stages)
    {
        static string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);
        static string Shots(List<(string Name, string Picture, string Enemies)> of) => string.Join("|", Enumerable.Range(1, 15).Select(s => LadderPrompts.RunPicturePrompt(of[s - 1].Picture, 3, s)));
        var story = new LadderPrompts.RunStory("a quiet bar", ["one", "two.", "three", "four"]);
        var full = LadderCriteria.Join("une \"sorcière\"", [("pas de sourire", "souriante"), ("", "x"), ("robe → usée", "robe\ndorée")]);
        var who = LadderCriteria.Join("une sorcière", [("a", "b")], LadderCriteria.PersonOf(["", "35 ans", "", "", "longue tresse"], "cicatrice,\nsourcils \"épais\""), "un homme");
        var solo = LadderPrompts.ParseRunStages("{\"scene\":\"a photo.\"," + stages, 0, 0, LadderPrompts.WithNamed("tracer au repos", "{\"names\":[\"Tracer from Overwatch\",\"Nobody\"]}"))!;
        var lines = new Dictionary<string, string>
        {
            ["J"] = Json(LadderPrompts.RunStagesQuestion("un \"gâteau\"\nqui grandit", 5)),
            ["K"] = Json(LadderPrompts.StoryStagesQuestion("une \"histoire\"", story, 5)),
            ["L"] = Json(full) + Json(LadderPrompts.StoryQuestion(full)) + Json(LadderPrompts.RunStagesQuestion(full, 5)) + Json(LadderPrompts.StoryStagesQuestion(full, story, 5)),
            ["M"] = Json(string.Join("|", Enumerable.Range(0, 12).SelectMany(r => Enumerable.Range(1, 15).Select(s => LadderPrompts.RunPicturePrompt("x.", r, s))))),
            ["N"] = Json(who) + Json(string.Join("|", LadderCriteria.PersonKinds.Select(k => k.Name + ":" + string.Join(",", k.Choices)))) + Json(LadderPrompts.RunStagesQuestion(who, 5)) + Json(LadderPrompts.StoryStagesQuestion(who, story, 5))
                + Json(Shots(LadderPrompts.ParseRunStages("{" + stages, 0, 0, LadderCriteria.Join("x", [], "a", "b"))!)),
            ["O"] = Json(LadderPrompts.NamesQuestion("tracer \"au\" repos") + LadderCriteria.PersonOf(["une femme"], "gants noirs", "Tracer, d'Overwatch") + Shots(solo)),
        };
        if (!File.Exists(file)) { check(false, "questions: the phone's test file is there"); return; }
        var held = File.ReadAllText(file);
        var written = string.Join("\n", held.Split('\n').Select(l => l.IndexOf('=') is var at and > 0 && lines.TryGetValue(l[..at], out var now) ? l[..(at + 1)] + now + (l.EndsWith('\r') ? "\r" : "") : l));
        if (Environment.GetEnvironmentVariable("ECRIRE_LIEU_PC") == "1") File.WriteAllText(file, held = written);
        check(held == written, "questions: the phone's test file holds the PC's questions and prompts");
    }

    private static readonly string[] Vague = ["Concentration", "Première course", "La cour", "Au repos", "Sous pression", "Le thé refroidit", "Surprise"];
    private static readonly string[] Placed = ["Course sur les toits du port", "Une lettre lue sous le porche", "Halte au bord du lac", "Du thé à l'auberge", "Assise près d’une fenêtre", "Au-dessus des nuages"];

    private static readonly string[] Titles = ["Troisième étage", "3e étage", "Étage 7", "15ème étage : le trône", "Premier étage de la tour", "Le dixième étage – la Danse", "La taverne, 2e étage", "Niveau trois", "Premier pas", "Le vieux palier", "Danse sur l'étagère", "XIIe étage"];

    private static readonly System.Text.Json.JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
