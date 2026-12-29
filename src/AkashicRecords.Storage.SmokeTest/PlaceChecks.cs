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
        var told = LadderPrompts.StoryStagesQuestion(text, story);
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
            return Task.FromResult(q.Contains("images d'une même série") ? "{\"1\":\"Le thé refroidit.\",\"2\":\"Étage 4\"}" : q.Contains("STORY") ? "{\"stories\":[]}" : "{" + stages.Replace("\"N3\"", "\"Troisième étage\"").Replace("\"N4\"", "\"4e étage\""));
        }
        var written = AkashicRecords.Infrastructure.Persistence.GameSeries.WriteStagesAsync(Answer, named, 0, 0, null).GetAwaiter().GetResult();
        check(LadderPrompts.NeedsTitle("3e étage", named) && LadderPrompts.NeedsTitle("Tracer d'Overwatch", named) && !LadderPrompts.NeedsTitle("3e étage : la cour", named) && !LadderPrompts.NeedsTitle("La cour", named)
              && written[2].Name == "Le thé refroidit" && written[3].Name == "Tracer d'Overwatch" && written[0].Name == "N1" && asks.Count(q => q.Contains("images d'une même série")) == 1
              && asks[^1].Contains("1. Thing 3.") && asks[^1].Contains("2. Thing 4.") && LadderPrompts.ParseTitles("{\"2\":\"3e étage\"}", 2, named) is null
              && LadderPrompts.ParseTitles("{\"1\":\"Un\",\"3\":\"Trois\",\"4\":\"un\"}", 4, named)!.SequenceEqual(["Un", "", "Trois", ""]),
            "titles: a picture left with a floor's number gets one written from its sentence");

        var lines = new[] { text, asked[0], asked[12], LadderPrompts.RunStagesQuestion(simple, 5), told, LadderCriteria.Line(text), english[3].Picture, string.Join("|", LadderPrompts.Moods), string.Join("|", Titles), string.Join("|", titles) }.Select(l => System.Text.Json.JsonSerializer.Serialize(l, Plain)).ToList();
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "android", "app"))) root = Path.GetDirectoryName(root);
        var file = root is null ? "" : Path.Combine(root, "android", "app", "src", "test", "resources", "ladder", "lieu-pc.txt");
        if (file.Length > 0 && Environment.GetEnvironmentVariable("ECRIRE_LIEU_PC") == "1") File.WriteAllText(file, string.Join("\n", lines) + "\n");
        check(File.Exists(file) && File.ReadAllLines(file).SequenceEqual(lines), "place: the phone's test file holds these questions");
    }

    private static readonly string[] Titles = ["Troisième étage", "3e étage", "Étage 7", "15ème étage : le trône", "Premier étage de la tour", "Le dixième étage – la Danse", "La taverne, 2e étage", "Niveau trois", "Premier pas", "Le vieux palier", "Danse sur l'étagère", "XIIe étage"];

    private static readonly System.Text.Json.JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
