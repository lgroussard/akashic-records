using System.Text;
using System.Text.Json;

namespace AkashicRecords.Domain;

/// <summary>
/// What the Ladder asks the AI and how its answers are read, pure (no I/O): the PC and the phone (android
/// .../ladder/LadderPrompts.kt) send the same words and read answers the same way.
///
/// Work to do for a game (whichever device does it; the phone through the compute box, see ComputeBox "ask"):
///   stages  : ask(<see cref="StagesQuestion"/>, <see cref="AnswerLength"/>) → <see cref="ParseStages"/> → LadderStage rows 1..15
///   tools   : ask(<see cref="ToolsQuestion"/>, …) → <see cref="ParseTools"/> → LadderTool rows of that tier
///             (+ the proposed currency when the game has none)
///   icon    : generate(<see cref="IconPrompt"/>, IconSide x IconSide) → stored, LadderTool.IconPath
///   picture : stage 1 = generate(<see cref="FirstPicturePrompt"/>, PictureSide x PictureSide);
///             stage k > 1 = edit of stage k-1's picture, engine "qwen", whole picture, keep_colors,
///             prompt <see cref="EditPrompt"/> → LadderShot(round, k)
/// One retry when an answer cannot be read.
/// </summary>
public static class LadderPrompts
{
    public const int AnswerLength = 1800;
    public const int PictureSide = 1024;
    public const int IconSide = 512;
    /// <summary>Icons are kept this size (JPEG).</summary>
    public const int IconStoredSide = 192;

    public static string StagesQuestion(string subject) =>
        "You design a series of 15 pictures of ONE single subject that evolves, for a game. The player described it (in French): \""
        + Clean(subject) + "\".\n"
        + "Write the 15 stages of this same subject, from the humblest, smallest and simplest (stage 1) to the most grand and legendary (stage 15). "
        + "Each stage must clearly outdo the one before it. It is always the same one subject transforming itself: never add a second subject, "
        + "never add people or objects around it, nothing accumulates.\n"
        + "For each stage give \"name\": a short French name (2 to 5 words), and \"picture\": one concrete English sentence describing how the "
        + "subject looks at this stage (shape, size, materials, details) for an image generator; never describe the background.\n"
        + "Also give \"scene\": one English sentence describing the fixed framing, simple background, lighting and art style shared by all pictures.\n"
        + "Answer with JSON only, no other text: {\"scene\":\"...\",\"stages\":[{\"name\":\"...\",\"picture\":\"...\"}]}";

    public static string ToolsQuestion(string theme, int tier, IReadOnlyList<string> earlier, bool wantCurrency)
    {
        var b = new StringBuilder();
        b.Append("You design the tools of an idle game. Its theme (in French): \"").Append(Clean(theme)).Append("\".\n");
        b.Append("Write the next ").Append(LadderMath.TierSize).Append(" tools of the ladder (tier ").Append(tier + 1).Append("). ");
        if (earlier.Count > 0)
            b.Append("The earlier tools, from weakest to strongest, are: ").Append(string.Join(", ", earlier.Select(Clean))).Append(". ")
             .Append("Every new tool must be far more powerful than all of them. ");
        else b.Append("Start humble and small. ");
        b.Append("Each tool must clearly outdo the one before it (humble to legendary). They must be real tools, instruments, machines, ")
         .Append("vehicles or workplaces of the theme, things one works WITH: never people, animals, ingredients, products or results, and no repeats.\n");
        b.Append("For each give \"name\": a short French name (1 to 4 words), and \"icon\": one English sentence describing a simple icon of it ")
         .Append("(the single object, centered).\n");
        if (wantCurrency) b.Append("Also give \"currency\": a short French plural noun for the game's money, fitting the theme.\n");
        b.Append("Answer with JSON only, no other text: {");
        if (wantCurrency) b.Append("\"currency\":\"...\",");
        b.Append("\"tools\":[{\"name\":\"...\",\"icon\":\"...\"}]}");
        return b.ToString();
    }

    public static string FirstPicturePrompt(LadderStage first) => first.Picture;

    public static string EditPrompt(LadderStage next) =>
        "Transform the subject into this: " + next.Picture.TrimEnd('.') + ". It is the same subject, grown into its next stage. "
        + "Keep exactly the same framing, background, lighting and art style. Do not add any other subject.";

    public static string IconPrompt(LadderTool tool) =>
        "A simple flat game icon: " + (tool.Icon.Length > 0 ? tool.Icon.TrimEnd('.') : tool.Name)
        + ". One single object, centered, bold clean shapes, soft colours, thick outline, plain light background, no text, no letters.";

    // ================================================================ the roguelike (docs/ladder-rogue/RULES.md)
    //   run stages : ask(RunStagesQuestion(subject, twist), RunAnswerLength) → ParseRunStages → LadderStage rows (Round = run)
    //   enemy      : generate(EnemyPrompt(look), EnemySide²) → LadderShot(round, EnemyStage(floor, e))
    //   picture    : stage 1 generated, stage k an edit of k-1 (RunEditPrompt) → LadderShot(round, k)
    //   weak points: see(picture, WeakSpotQuestion(hint)) → ParseBoxes → CleanZones → LadderShot.Zones

    public const int RunAnswerLength = 4000;
    public const int EnemySide = 512;

    /// <summary>A run's twist: (French name shown, English words for the AI). Rolled per run, so runs differ.</summary>
    public static readonly (string Name, string Words)[] Twists =
    [
        ("Hiver", "in deep winter, with snow, frost and icicles"),
        ("Automne", "in autumn, with falling leaves and warm orange light"),
        ("Printemps", "in spring, with blossoms, flowers and fresh green"),
        ("Été brûlant", "in a scorching summer, with blazing sun and heat haze"),
        ("Nuit étoilée", "at night under a starry sky, lit by lanterns"),
        ("Vapeur et laiton", "in a steampunk world of brass, gears and steam"),
        ("Antiquité", "in Greco-Roman antiquity, with marble, columns and laurels"),
        ("Moyen Âge", "in the Middle Ages, with stone castles, banners and torches"),
        ("Futur lointain", "in a far future, with sleek metal, neon and holograms"),
        ("Sous la mer", "under the sea, with corals, bubbles and blue light"),
        ("Dans les nuages", "high in the clouds, on floating islands"),
        ("Jungle", "in a lush jungle, with giant leaves, vines and mist"),
        ("Désert", "in a desert, with dunes, oases and golden light"),
        ("Japon d'Edo", "in Edo-period Japan, with paper lanterns, wood and cherry trees"),
        ("Années folles", "in the 1920s, art deco, gold and black lacquer"),
        ("Cristal", "in a world of crystal and gemstones, glittering and translucent"),
    ];

    /// <summary>The five ranks of a run's pictures, three floors each: what the AI is told to imagine, and what the image
    /// generator is told. The pictures get richer floor after floor, whatever the subject.</summary>
    public static readonly (string Letter, string Scene, string Words)[] Ranks =
    [
        ("D", "one subject in a simple pose, an almost bare place, no extra objects", "a very simple picture: simple pose, almost bare backdrop, flat even light, few details"),
        ("C", "a simple place with a few plain elements around the subject", "a simple setting with a few plain elements, soft ordinary light"),
        ("B", "a clear mood: one strong light, the hour or the weather, materials you can almost touch", "a strong mood: one striking light source, atmosphere, visible textures and materials"),
        ("A", "a full scene: things in the foreground, an action, a background full of objects", "a full scene with a foreground, a middle ground and a background, contrasting lights, dynamic pose, many small details"),
        ("S", "a grand spectacle: an immense place, several things happening near and far", "an epic wide composition: spectacular light, deep perspective, many things to discover near and far, extremely rich intricate detail everywhere"),
    ];

    /// <summary>The rank (0 = D … 4 = S) of floor `stage` (1..15).</summary>
    public static int RankOf(int stage) => Math.Clamp((stage - 1) * Ranks.Length / LadderMath.Stages, 0, Ranks.Length - 1);

    // How rich each floor's picture must be, for the stages questions.
    private static string RichnessPlan() =>
        "The pictures also get richer with the floors, whatever the subject; each \"picture\" sentence must follow this:\n"
        + string.Concat(Ranks.Select((r, i) => "Floors " + (i * 3 + 1) + " to " + (i * 3 + 3) + ": " + r.Scene + ".\n"));

    // The player's criteria (LadderCriteria) with their pace, for the stages questions; "" without any.
    private static string CriteriaPlan(List<(string From, string To)> criteria) => criteria.Count == 0 ? "" :
        "On top of everything else, this evolves from the first floor to the last (the player's words, in French):\n"
        + string.Concat(criteria.Select((c, i) => (i + 1) + ". from \"" + Clean(c.From) + "\" to \"" + Clean(c.To) + "\"\n"))
        + "Floor 1 is exactly at the start, floor 15 exactly at the end, and the floors between move at this pace: "
        + string.Join(", ", Enumerable.Range(1, LadderMath.Stages).Select(s => "floor " + s + " " + ((s - 1) * 100 + 7) / 14 + "%"))
        + ".\nBetween the two ends, invent intermediate states that can clearly be seen, each floor visibly further than the one before. This may change the look described elsewhere.\nFor each floor also give \"evolving\": one short English phrase of at most 20 words with the visible state of each of these at this floor; \"picture\" must agree with it.\n";

    private static string StagesFormat(bool evolving) =>
        "Answer with JSON only, no other text: {\"scene\":\"...\",\"stages\":[{\"name\":\"...\",\"picture\":\"...\"" + (evolving ? ",\"evolving\":\"...\"" : "") + "}]}";

    /// <summary>`text` = the game's Subject, with its criteria (<see cref="LadderCriteria"/>).</summary>
    public static string RunStagesQuestion(string text, int twist)
    {
        var (subject, criteria) = LadderCriteria.Split(text);
        var t = Twists[Math.Clamp(twist, 0, Twists.Length - 1)];
        return "You design the 15 floors of one run of a roguelike game. The player described its subject (in French): \"" + Clean(subject) + "\".\n"
            + "This run's twist: everything happens " + t.Words + ". Every stage follows this twist.\n"
            + "Write the 15 stages of this same subject, from the humblest, smallest and simplest (stage 1) to the most grand and legendary (stage 15). "
            + "Each stage must clearly outdo the one before it. It is always the same one subject transforming itself, never a second subject. Show it in a different pose, action or moment at every stage.\n"
            + "For each stage give \"name\": a short French name (2 to 5 words); \"picture\": one concrete English sentence for an image generator "
            + "of at most 40 words describing the subject at this stage (shape, size, materials, details) AND the place around it: a setting that fits this stage and "
            + "grows with it (from a modest place at stage 1 to a grandiose one at stage 15), with real background details.\n"
            + RichnessPlan() + CriteriaPlan(criteria)
            + "Also give \"scene\": one English sentence describing the art style shared by every picture (never the light, the detail nor the mood).\n"
            + StagesFormat(criteria.Count > 0);
    }

    /// <summary>A story the player told for a run: where it happens and who, then its moments in order (English).</summary>
    public sealed record RunStory(string Setting, List<string> Steps);

    /// <summary>
    /// First question of a run's stages: is the player's description a story (ordered moments: first this, then that,
    /// finally this), maybe several stories, one per run? Its steps are then spread evenly over the 15 floors by
    /// <see cref="StoryStagesQuestion"/>, instead of the AI rushing through them in the first pictures.
    /// </summary>
    public static string StoryQuestion(string text) =>
        "The player of a game described, in French, the 15 pictures they want for the floors of a run: \"" + Clean(LadderCriteria.Split(text).Subject) + "\".\n"
        + "Decide whether this is a STORY: an ordered series of moments or changes (for example first this, then that, finally this). "
        + "It may hold several separate stories, one per run (a first one, a second one, a third one...).\n"
        + "For each story give \"setting\": one English sentence with the place and the subject (who or what, their look), and \"steps\": "
        + "its moments in the player's order, one short English sentence each, keeping every detail the player gave (clothes, expressions, actions), "
        + "never adding moments of your own and never merging two of them.\n"
        + "A description that is not a story (one subject that simply grows) gets an empty list.\n"
        + "Answer with JSON only, no other text: {\"stories\":[{\"setting\":\"...\",\"steps\":[\"...\",\"...\"]}]}";

    /// <summary>The story of run `run` (the stories taken in turn, run after run); a story with fewer than 2 steps, or
    /// none, gives empty Steps (the usual stages then). Null when the answer cannot be read.</summary>
    public static RunStory? ParseStory(string answer, int run)
    {
        if (Json(answer) is not { } root) return null;
        if (!root.TryGetProperty("stories", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var stories = new List<RunStory>();
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array) continue;
            var kept = steps.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => Short(Clean(s.GetString() ?? ""), 300))
                .Where(s => s.Length > 0).Take(LadderMath.Stages).ToList();
            if (kept.Count >= 2) stories.Add(new RunStory(Short(Clean(Text(e, "setting")), 300), kept));
        }
        return stories.Count == 0 ? new RunStory("", []) : stories[Math.Max(0, run) % stories.Count];
    }

    /// <summary>How a story speeds up: floor `s` of 15 stands at ((s-1)/14)^StoryCurve of the way. Above 1, the early
    /// steps get more floors and the last ones fewer, so the end (the biggest reward) comes late and fast, never over
    /// half the run.</summary>
    public const double StoryCurve = 1.6;

    /// <summary>Where floor `stage` (1..15) stands in a story of `steps` steps, paced by <see cref="StoryCurve"/>: the
    /// first step at floor 1, the last at floor 15 only; in between, how far it is from one step to the next, in words.</summary>
    public static string StoryBeat(RunStory story, int stage)
    {
        var n = story.Steps.Count;
        var p = Math.Pow((double)(stage - 1) / (LadderMath.Stages - 1), StoryCurve) * (n - 1);
        var k = (int)Math.Floor(p + 1e-9);
        var f = p - k;
        string Step(int i) => "step " + (i + 1) + " (" + story.Steps[i].TrimEnd('.') + ")";
        if (k >= n - 1 || f < 0.12) return "exactly " + Step(Math.Min(k, n - 1));
        if (f < 0.4) return "just after " + Step(k) + ", the first signs of " + Step(k + 1);
        if (f < 0.65) return "halfway from " + Step(k) + " to " + Step(k + 1);
        return "almost at " + Step(k + 1) + ", but not fully yet";
    }

    /// <summary>The stages of a story run: the code's floor-by-floor plan (<see cref="StoryBeat"/>) is given to the AI,
    /// so the steps are paced over the whole run. The story keeps its own places (no twist). Same answer as
    /// <see cref="RunStagesQuestion"/> (read by <see cref="ParseRunStages"/>).</summary>
    public static string StoryStagesQuestion(string text, RunStory story)
    {
        var (subject, criteria) = LadderCriteria.Split(text);
        var plan = string.Join("\n", Enumerable.Range(1, LadderMath.Stages).Select(s => "Floor " + s + ": " + StoryBeat(story, s) + "."));
        return "You design the 15 floors of one run of a game: one story told in 15 pictures, one per floor. The player described it (in French): \"" + Clean(subject) + "\".\n"
            + (story.Setting.Length > 0 ? "Setting and subject: " + story.Setting + "\n" : "")
            + "The story's steps, in order:\n" + string.Join("\n", story.Steps.Select((s, i) => (i + 1) + ". " + s)) + "\n"
            + "The steps are spread out over the whole run, slowly at first and faster near the end; the last step is for floor 15 alone. Follow this plan exactly, "
            + "floor by floor: every picture goes further than the one before, never jumping ahead of its floor's place in the plan and never going back. "
            + "Between two steps, show the gradual moments in between.\n"
            + plan + "\n"
            + "It is always the same subject (same person or thing, same look) in every picture, never a second main subject.\n"
            + "Two floors in a row must never look alike: at every floor change the pose and the action, the camera angle or distance, and the spot in the place "
            + "(or the place itself when the story allows it), even where the story only moves a little. Every floor gets its own name, never the name of another floor with a word changed.\n"
            + "A floor's name says what is seen in its picture (the action, the spot, an object, the mood), never where the floor sits in the plan: "
            + "no words like first, halfway, almost, just after, start, step, nor their French versions (premier, à moitié, presque, début, étape).\n"
            + "For each floor give \"name\": a short French name (2 to 5 words); \"picture\": one concrete English sentence for an image generator "
            + "of at most 40 words describing the subject at this moment (look, clothes, expression, pose, action) AND the place around it, with real background details.\n"
            + RichnessPlan() + CriteriaPlan(criteria)
            + "Also give \"scene\": one English sentence describing the art style shared by every picture (never the light, the detail nor the mood).\n"
            + StagesFormat(criteria.Count > 0);
    }

    /// <summary>The enemies' bestiary: (French name, English look). Enemies never come from the player's subject; they
    /// are picked from here per run and floor, dressed in the run's twist (<see cref="RunEnemies"/>).</summary>
    public static readonly (string Name, string Look)[] Bestiary =
    [
        ("Gobelin", "a sly goblin with a crooked dagger"),
        ("Diablotin", "a grinning little imp with bat wings"),
        ("Gelée", "a wobbly slime blob with two angry eyes"),
        ("Squelette", "a rattling skeleton warrior with a rusty sword"),
        ("Chauve-souris", "a snarling bat"),
        ("Araignée", "a hairy spider with glowing eyes"),
        ("Loup", "a snarling grey wolf"),
        ("Golem", "a stone golem with glowing runes"),
        ("Spectre", "a floating ghost in tattered robes"),
        ("Champignon", "a walking poisonous mushroom with fangs"),
        ("Rat géant", "a rat with red eyes and sharp teeth"),
        ("Scorpion", "a scorpion with a raised glowing stinger"),
        ("Corbeau", "a black raven with sharp claws"),
        ("Gargouille", "a stone gargoyle with spread wings"),
        ("Serpent", "a coiled serpent with shining scales"),
        ("Épouvantail", "a living scarecrow with a carved grin"),
        ("Armure hantée", "an empty suit of armour moving on its own"),
        ("Kobold", "a scaly kobold with a spear"),
        ("Feu follet", "a mischievous will-o'-the-wisp of flame"),
        ("Crapaud", "a fat warty toad with a long tongue"),
        ("Mimique", "a treasure chest monster with teeth and a tongue"),
        ("Ours", "an angry bear"),
        ("Harpie", "a screeching harpy with feathered wings"),
        ("Troll", "a brutish troll with a wooden club"),
        ("Sanglier", "a charging wild boar with big tusks"),
        ("Mante", "a praying mantis with blade arms"),
        ("Automate", "a clockwork automaton soldier"),
        ("Élémentaire", "a swirling elemental spirit"),
        ("Minotaure", "a minotaur with a double axe"),
        ("Basilic", "a basilisk lizard with a crest"),
        ("Wyverne", "a wyvern with leathery wings"),
        ("Liche", "a skeletal sorcerer with a glowing staff"),
    ];

    /// <summary>The two enemies of `floor` in run `run`, as a stage row's Enemies JSON: two different bestiary entries
    /// (picked from the run and floor, so runs differ), growing with the floor and dressed in the twist. Nothing of the
    /// player's subject goes in them.</summary>
    public static string RunEnemies(int twist, int run, int floor)
    {
        var words = Twists[Math.Clamp(twist, 0, Twists.Length - 1)].Words;
        var size = floor <= 5 ? "small" : floor <= 10 ? "fearsome" : "colossal legendary";
        var n = Bestiary.Length;
        var a = (int)(((long)run * 7919 + (long)floor * 104729 + 13) % n);
        var b = (a + 1 + (int)(((long)run * 31 + floor * 17) % (n - 1))) % n;
        var picks = new[] { Bestiary[a], Bestiary[b] };
        return "[" + string.Join(",", picks.Select(x => "{\"name\":" + JsonSerializer.Serialize(x.Name) + ",\"look\":"
            + JsonSerializer.Serialize("a " + size + " " + x.Look.Substring(x.Look.IndexOf(' ') + 1) + ", " + words) + "}")) + "]";
    }

    /// <summary>The 15 stages of a run (name, picture with its setting, enemies as JSON [{"name","look"}x2] from
    /// <see cref="RunEnemies"/>); the shared scene goes into stage 1's picture. Null when unreadable or short.</summary>
    public static List<(string Name, string Picture, string Enemies)>? ParseRunStages(string answer, int twist, int run)
    {
        if (Json(answer) is not { } root) return null;
        var scene = Short(Text(root, "scene"), 300);
        if (!root.TryGetProperty("stages", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var stages = new List<(string, string, string)>();
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var name = Text(e, "name");
            var picture = Text(e, "picture");
            if (name.Length == 0 || picture.Length == 0) continue;
            var evolving = Text(e, "evolving"); // the criteria at this floor: always said in the picture's sentence
            if (evolving.Length > 0) picture = Short(picture, 500).TrimEnd('.') + ". " + Short(evolving, 300);
            stages.Add((Short(name, 60), Short(picture, 800), RunEnemies(twist, run, stages.Count + 1)));
            if (stages.Count == LadderMath.Stages) break;
        }
        if (stages.Count < LadderMath.Stages) return null;
        if (scene.Length > 0) for (var i = 0; i < stages.Count; i++) stages[i] = (stages[i].Item1, stages[i].Item2.TrimEnd('.') + ". " + scene, stages[i].Item3);
        return stages;
    }

    /// <summary>The enemies (name, look) of a stage row's Enemies JSON (two; placeholders when unreadable).</summary>
    public static List<(string Name, string Look)> Enemies(string json)
    {
        var list = new List<(string, string)>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Object) list.Add((Text(e, "name"), Text(e, "look")));
        }
        catch (JsonException) { }
        while (list.Count < 2) list.Add(("Ennemi", "a small menacing creature"));
        return list;
    }

    /// <summary>LadderShot.Stage of enemy `e` (0, 1) of `floor`: kept apart from the stage pictures (1..15).</summary>
    public static int EnemyStage(int floor, int e) => 100 + floor * 2 + e;
    public static bool IsEnemyStage(int stage) => stage > 100;

    public static string EnemyPrompt(string look) =>
        "An enemy for a game: " + look.TrimEnd('.') + ". One single figure, centered, full body, facing the viewer, "
        + "on a simple softly blurred background, detailed digital illustration, no text, no letters.";

    /// <summary>Camera framings for the stage pictures: each stage gets another one (two stages in a row never share it),
    /// so the reward pictures change pose and angle, not only details.</summary>
    public static readonly string[] Framings =
    [
        "wide establishing shot showing the whole place", "dynamic low-angle shot looking up at it", "close-up portrait framing",
        "three-quarter view, seen from the side", "seen from above, high angle", "action shot in mid-movement",
        "centered heroic front view", "over-the-shoulder view from behind", "medium shot, slightly tilted dramatic angle",
    ];

    /// <summary>The prompt of a stage picture: generated fresh each time (no edit of the stage before, which kept the same
    /// pose and could come back unchanged), with the run's framing for this stage.</summary>
    public static string RunPicturePrompt(string picture, int run, int stage) =>
        picture.TrimEnd('.') + ". " + FramingOf(run, stage) + ", " + Ranks[RankOf(stage)].Words + ", no text, no letters.";

    // Framings that hold a whole scene, for the ranks A and S (indexes in Framings).
    private static readonly int[] WideFramings = [0, 1, 4, 5, 6];

    /// <summary>The framing of a stage: never the one of the stage before. The lowest rank never shows « the whole place »
    /// (it is almost bare), the two highest never close in on a detail.</summary>
    public static string FramingOf(int run, int stage)
    {
        int Usual(int s) => (int)(((long)run * 5 + (long)s * 4) % Framings.Length);
        var rank = RankOf(stage);
        if (rank < 3) return rank == 0 && Usual(stage) == 0 ? "plain full view, centered" : Framings[Usual(stage)];
        const int first = 10; // the first floor of rank A
        var shift = WideFramings[(int)(((long)run + first) % WideFramings.Length)] == Usual(first - 1) ? 1 : 0;
        return Framings[WideFramings[(int)(((long)run + stage + shift) % WideFramings.Length)]];
    }

    public static string RunEditPrompt(LadderStage next) =>
        "Transform the subject and its surroundings into this: " + next.Picture.TrimEnd('.') + ". It is the same subject, grown into its next stage, "
        + "and the setting changes to fit it. Keep exactly the same art style and lighting. Do not add any other main subject.";

    public static string WeakSpotQuestion(string? hint) =>
        "This picture is an enemy in a clicker game. Find 2 to 4 weak points of the main subject, where the player clicks for a critical hit: "
        + "small, distinct parts of the subject itself, never the background. "
        + (string.IsNullOrWhiteSpace(hint) ? "" : "The player chose what the weak points are (in French): \"" + Clean(hint) + "\". Find exactly those. ")
        + "Answer with JSON only: [{\"label\":\"short English name\",\"bbox_2d\":[x1,y1,x2,y2]}], coordinates from 0 to 1000 relative to the picture's width and height.";

    /// <summary>The boxes (0..1000) of a weak points answer, whatever text is around its JSON array.</summary>
    public static List<(double X1, double Y1, double X2, double Y2)> ParseBoxes(string answer)
    {
        var list = new List<(double, double, double, double)>();
        if (string.IsNullOrWhiteSpace(answer)) return list;
        var think = answer.LastIndexOf("</think>", StringComparison.Ordinal);
        if (think >= 0) answer = answer[(think + 8)..];
        int start = answer.IndexOf('['), end = answer.LastIndexOf(']');
        if (start < 0 || end <= start) return list;
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)], new JsonDocumentOptions { AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("bbox_2d", out var b) || b.ValueKind != JsonValueKind.Array || b.GetArrayLength() != 4) continue;
                var v = b.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : double.NaN).ToArray();
                if (v.Any(double.IsNaN)) continue;
                list.Add((Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3])));
            }
        }
        catch (JsonException) { }
        return list;
    }

    public const double ZoneMaxSide = 200, ZoneMinSide = 70;
    public const int ZonesMax = 4;

    /// <summary>
    /// The pink zones kept from the boxes (`first` = asked with the player's hint, then `more` = the AI's own pick, used
    /// only while fewer than 2): clamped to the picture, big ones shrunk to ZoneMaxSide around their centre (crits stay
    /// hard to land), tiny ones grown to ZoneMinSide, repeats dropped, 4 at most; none at all = the middle of the picture.
    /// JSON for LadderShot.Zones: [[x1,y1,x2,y2],...] in 0..1000.
    /// </summary>
    public static string CleanZones(IEnumerable<(double X1, double Y1, double X2, double Y2)> first, IEnumerable<(double X1, double Y1, double X2, double Y2)>? more = null)
    {
        var kept = new List<(double X1, double Y1, double X2, double Y2)>();
        void Take(IEnumerable<(double X1, double Y1, double X2, double Y2)> boxes, bool onlyToTwo)
        {
            foreach (var b in boxes)
            {
                if (kept.Count >= ZonesMax || (onlyToTwo && kept.Count >= 2)) return;
                double cx = (b.X1 + b.X2) / 2, cy = (b.Y1 + b.Y2) / 2;
                var w = Math.Clamp(b.X2 - b.X1, ZoneMinSide, ZoneMaxSide);
                var h = Math.Clamp(b.Y2 - b.Y1, ZoneMinSide, ZoneMaxSide);
                cx = Math.Clamp(cx, w / 2, 1000 - w / 2);
                cy = Math.Clamp(cy, h / 2, 1000 - h / 2);
                var z = (cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2);
                if (kept.Any(k => Math.Abs((k.X1 + k.X2) / 2 - cx) < 40 && Math.Abs((k.Y1 + k.Y2) / 2 - cy) < 40)) continue;
                kept.Add(z);
            }
        }
        Take(first, false);
        if (more is not null) Take(more, true);
        if (kept.Count == 0) kept.Add((400, 400, 600, 600));
        return "[" + string.Join(",", kept.Select(k => "[" + string.Join(",", new[] { k.X1, k.Y1, k.X2, k.Y2 }
            .Select(v => Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]")) + "]";
    }

    /// <summary>Side (0..1000) of a weak point the player places by tapping.</summary>
    public const double ZoneTapSide = 140;

    /// <summary>
    /// The player places weak points by hand: a tap inside a zone removes it, a tap elsewhere adds one centred on it
    /// (ZoneTapSide, kept inside the picture) while there are fewer than ZonesMax. Returns the new list.
    /// </summary>
    public static List<(double X1, double Y1, double X2, double Y2)> ToggleZone(IReadOnlyList<(double X1, double Y1, double X2, double Y2)> zones, double x, double y)
    {
        var list = zones.ToList();
        var hit = list.FindIndex(z => x >= z.X1 - 10 && x <= z.X2 + 10 && y >= z.Y1 - 10 && y <= z.Y2 + 10);
        if (hit >= 0) { list.RemoveAt(hit); return list; }
        if (list.Count >= ZonesMax) return list;
        var h = ZoneTapSide / 2;
        double cx = Math.Clamp(x, h, 1000 - h), cy = Math.Clamp(y, h, 1000 - h);
        list.Add((cx - h, cy - h, cx + h, cy + h));
        return list;
    }

    /// <summary>The zones of a LadderShot.Zones value (0..1000); empty when none or unreadable.</summary>
    public static List<(double X1, double Y1, double X2, double Y2)> Zones(string json)
    {
        var list = new List<(double, double, double, double)>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var z in doc.RootElement.EnumerateArray())
                    if (z.ValueKind == JsonValueKind.Array && z.GetArrayLength() == 4)
                    {
                        var v = z.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0).ToArray();
                        list.Add((v[0], v[1], v[2], v[3]));
                    }
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>The 15 stages (name, picture) from an answer, the shared scene put into stage 1's picture; null when it
    /// cannot be read or has fewer than 15 usable stages.</summary>
    public static List<(string Name, string Picture)>? ParseStages(string answer)
    {
        if (Json(answer) is not { } root) return null;
        {
            var scene = Text(root, "scene");
            if (!root.TryGetProperty("stages", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var stages = new List<(string, string)>();
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var name = Text(e, "name");
                var picture = Text(e, "picture");
                if (name.Length == 0 || picture.Length == 0) continue;
                stages.Add((Short(name, 60), Short(picture, 400)));
                if (stages.Count == LadderMath.Stages) break;
            }
            if (stages.Count < LadderMath.Stages) return null;
            if (scene.Length > 0) stages[0] = (stages[0].Item1, stages[0].Item2.TrimEnd('.') + ". " + Short(scene, 300));
            return stages;
        }
    }

    /// <summary>A tier of tools (name, icon) and the proposed currency ("" if none); null when unreadable or short.</summary>
    public static (List<(string Name, string Icon)> Tools, string Currency)? ParseTools(string answer)
    {
        if (Json(answer) is not { } root) return null;
        if (!root.TryGetProperty("tools", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var tools = new List<(string, string)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var name = Text(e, "name");
            if (name.Length == 0 || !names.Add(name)) continue;
            tools.Add((Short(name, 40), Short(Text(e, "icon"), 300)));
            if (tools.Count == LadderMath.TierSize) break;
        }
        if (tools.Count < LadderMath.TierSize) return null;
        return (tools, Short(Text(root, "currency"), 30));
    }

    // The JSON object in an answer: fences and any text around it ignored; null when none parses.
    private static JsonElement? Json(string answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return null;
        var think = answer.LastIndexOf("</think>", StringComparison.Ordinal);
        if (think >= 0) answer = answer[(think + 8)..];
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)],
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Text(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd();

    private static string Clean(string s) => s.Replace('"', '\'').Replace('\n', ' ').Trim();
}
