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

    /// <summary>What is left of each twist when the player chose the place: light and touches, never another place.</summary>
    public static readonly string[] Moods =
    [
        "cold winter light, frost in the air, breath visible",
        "warm orange autumn light",
        "fresh soft spring light, a few flowers",
        "blazing summer light and heat haze",
        "night, lit by lanterns and small lamps",
        "touches of brass, copper and steam",
        "touches of marble, linen and laurel",
        "torchlight, dark wood and banners",
        "neon light and sleek metal touches",
        "deep blue rippling light",
        "soft mist and pale airy light",
        "humid green light, a few big leaves",
        "dry golden light, dust in the air",
        "paper lanterns and dark lacquered wood touches",
        "art deco touches, gold and black",
        "glittering light, crystal reflections",
    ];

    /// <summary>The five ranks of a run's pictures, three floors each: what the AI is told to imagine, and what the image
    /// generator is told. The pictures get richer floor after floor, whatever the subject.</summary>
    public static readonly (string Letter, string Scene, string Words)[] Ranks =
    [
        ("D", "one subject in a simple pose, an almost bare place, no extra objects", "a very simple picture: simple pose, almost bare backdrop, flat even light, few details"),
        ("C", "a simple place with a few plain elements around the subject", "a simple setting with a few plain elements, soft ordinary light"),
        ("B", "a clear mood: one strong light, the hour or the weather, materials you can almost touch", "a strong mood: one striking light source, atmosphere, visible textures and materials, the background filled to the edges"),
        ("A", "a full scene: things in the foreground, an action, a background full of objects", "a full scene with a foreground, a middle ground and a background, contrasting lights, dynamic pose, many small details, the background filled to the edges"),
        ("S", "a grand spectacle: an immense place, several things happening near and far", "an epic wide composition: spectacular light, deep perspective, many things to discover near and far, extremely rich intricate detail everywhere"),
    ];

    /// <summary>The rank (0 = D … 4 = S) of floor `stage` (1..15).</summary>
    public static int RankOf(int stage) => Math.Clamp((stage - 1) * Ranks.Length / LadderMath.Stages, 0, Ranks.Length - 1);

    // How rich each floor's picture must be, for the stages questions.
    private static string RichnessPlan(bool placed) =>
        "The pictures also get richer with the floors, whatever the subject; each \"picture\" sentence must follow this:\n"
        + string.Concat(Ranks.Select((r, i) => "Floors " + (i * 3 + 1) + " to " + (i * 3 + 3) + ": " + (placed && PlacedScenes[i].Length > 0 ? PlacedScenes[i] : r.Scene) + ".\n"));
    // The scenes that spoke of a place of their own, once the player chose it.
    private static readonly string[] PlacedScenes = ["one subject in a simple pose, a bare corner of the place, no extra objects", "a simple corner of the place with a few plain elements around the subject", "", "", "a grand spectacle: the place at its widest and most spectacular, several things happening near and far"];

    /// <summary>The states of one criterion, from its start to its end, written once by the AI apart from the floors: the
    /// code then says the right one in every floor's picture (<see cref="CriteriaState"/>). Left to the AI inside the
    /// floors, the end came too early and was forgotten later.</summary>
    public static readonly string[] CriteriaStates = ["start", "faint", "halfway", "closer", "almost", "end"];

    // The player's criteria (LadderCriteria), for the stages questions; "" without any.
    private static string CriteriaPlan(List<(string From, string To)> criteria) => criteria.Count == 0 ? "" :
        "Apart from the floors, these things evolve during the run (the player's words, in French):\n"
        + string.Concat(criteria.Select((c, i) => (i + 1) + ". from \"" + Clean(c.From) + "\" to \"" + Clean(c.To) + "\"\n"))
        + "Give them first, in \"evolution\": one object per line above, in the same order, each with six short English phrases (at most 15 words) for an image generator: "
        + "\"start\" exactly the start; \"faint\" a first faint sign of the end; \"halfway\"; \"closer\" closer to the end; \"almost\" almost the end, held back a little; \"end\" exactly the end, at its fullest. "
        + "Each phrase says it as it is seen on the subject itself in the picture (a garment is worn, an expression is on the face), shows this one thing only, never the place, the light nor other objects, is complete on its own, never compares with another one, and is clearly different from the one before.\n"
        // Said apart, two criteria about the same thing (a face, a garment) contradicted each other in the picture.
        + (criteria.Count < 2 ? "" : "These things happen at the same time and ADD UP: none replaces, hides, cancels nor softens another, even when they touch the same thing (the same face, the same garment). "
            + "So give \"together\" next: the same six moments, each one English sentence of at most 50 words that shows ALL " + criteria.Count + " things at once at that moment, every one of them clearly visible, "
            + "as one picture that can exist. When two of them seem to exclude each other, say how both are seen at once; never drop one.\n")
        + "They are added to the pictures afterwards: a floor's \"name\" and \"picture\" never mention any of these things, not even in other words.\n";

    /// <summary>Which state (0 = the start … 5 = the end) a criterion shows at floor `stage`: the end at floor 15 only.</summary>
    public static int CriteriaState(int stage) => stage switch
    {
        <= 3 => 0,
        <= 6 => 1,
        <= 9 => 2,
        <= 12 => 3,
        < LadderMath.Stages => 4,
        _ => 5,
    };

    // The people the player describes (LadderCriteria.People) are put by the code in every picture, in the player's own words;
    // the AI that writes the floors is only told that they exist: shown their looks, it gave one's clothes to the other.
    private static string PeoplePlan(int people, bool placed, bool? someone) => people == 0 && someone == false
        ? "The player's subject is not a person: every \"picture\" shows it whole, as the main thing. Nobody is added beside it, not even far away; only people of the player's own sentence can be there.\n"
        : people == 0
        ? "A floor's \"picture\" never describes a person's face, hair, skin, age nor body, unless the player's sentence does. " + (placed ? "When the player's sentence has a person in it, every \"picture\" calls them \"an adult ...\", never small nor young; without one, nobody is in the pictures.\n" : "It calls every person an adult (for example an adult witch).\n")
        : "The look of each person is written elsewhere and added to every picture afterwards. So each \"picture\" starts with \"" + They(people) + "\" and says only the place and what happens there: never who they are, never their clothes, hats, hair, face nor body, never that they look alike, never seen from behind.\n";

    private static string They(int people) => people == 1 ? "This person" : "They";

    // The player's place (LadderCriteria.PlaceOf): asked for once, then said by the code in every picture. Left to the AI, a place without
    // an action of its own was soon forgotten.
    private static string PlaceRule(string place) => place.Length == 0 ? "" :
        "Everything happens in ONE place, or kind of place, chosen by the player (in French): \"" + Clean(place) + "\". Every picture is there and nowhere else, whatever the stage and whatever the story: no other building, no other landscape, no travel. What grows is the action, the light and how much of this place is seen; it never becomes a better place.\n"
        + "Give \"place\" first: one English phrase of at most 25 words for an image generator, that names this place exactly and three to five things always seen there (walls, floor, furniture, view), faithful to the player's words, without its light, its weather nor its season. It is added to every picture afterwards: a floor's \"picture\" never repeats it.\n";

    public const int FixedLength = 200;

    /// <summary>What never changes (LadderCriteria.FixedOf), worded once with its colours and shapes. A question of its own: told of it, the AI that writes the
    /// floors spoke of nothing else (a trunk without its tree).</summary>
    public static string FixedQuestion(string text) =>
        "The player of a game describes, in French, the pictures they want: \"" + Clean(LadderCriteria.Split(text).Subject) + "\". These things must look exactly the same in every picture: \"" + Clean(LadderCriteria.FixedOf(text)) + "\".\n"
        + "Give \"fixed\": one English phrase of at most 25 words for an image generator that names each of these things and its exact visible features (precise colour, shape, material), "
        + "faithful to the player's words, choosing one precise feature yourself where the player gives none. Only what is seen of these things: nothing about the rest of the subject, the place, the light nor the size."
        + (LadderCriteria.Split(text).Criteria is { Count: > 0 } criteria ? " What evolves (" + string.Join(" ; ", criteria.Select(c => "\"" + Clean(c.From) + "\" to \"" + Clean(c.To) + "\"")) + ") still evolves: say nothing about it." : "")
        + "\nExample: « les volets » of « une maison » → {\"fixed\":\"pale blue wooden shutters with peeling paint and black iron hinges\"}\nAnswer with JSON only.";

    /// <summary>The game's Subject with what never changes as the answer to <see cref="FixedQuestion"/> words it, in the player's own words when it cannot be read.</summary>
    public static string WithFixedSaid(string text, string answer) =>
        Json(answer) is { } root && Short(Clean(Text(root, "fixed")), 250) is { Length: > 0 } said ? LadderCriteria.WithFixed(text, said) : text;

    /// <summary>What a body does, one per floor: left to the AI, people stood in nine pictures out of fifteen.</summary>
    public static readonly string[] Postures =
    [
        "sitting, leaning forward, elbows on the knees, eyes on what the hands are doing",
        "crouching, one hand on the ground, looking to the side",
        "leaning one shoulder against something, arms loose, looking away",
        "in mid-step, walking past, eyes ahead",
        "down on one knee, both hands busy",
        "turned three quarters away, the face looking back over the shoulder",
        "bent over something, both arms stretched toward it",
        "sitting sideways, one leg folded, turned toward something out of the frame",
        "reaching up with one arm, on tiptoe",
        "sitting on the ground, back against something, legs stretched out",
        "caught while turning around, all the weight on one foot",
        "hurrying, leaning into the movement, one foot off the ground",
        "climbing, one foot much higher than the other, one hand gripping something",
        "landing from a jump, knees bent, arms out for balance",
        "pulling something heavy, the whole body leaning back",
        "perched on the edge of something high, feet hanging, looking far away",
    ];

    /// <summary>The posture of floor `stage`: never twice in a run, in another order for each twist.</summary>
    public static string PostureOf(int twist, int stage) => Postures[(int)(((long)twist * 3 + (long)stage * (2 * (twist % 8) + 1)) % Postures.Length)];

    // The floor-by-floor plan is only for a sentence that has someone in it (`someone`: said by the answer to SomeoneQuestion, null = not known): given for a
    // tree, it made the AI put a person beside it.
    private static string PosturePlan(int people, int twist, bool story, bool? someone) => people == 0 && someone == false ? "" : people == 0 && someone is null
        ? "When the player's sentence has a person in it, that person never poses, never looks at the camera and never simply stands: another posture at every floor (sitting, crouching, leaning, kneeling, walking past, reaching up, climbing, turning around, bent over something). When it has none, nobody is added: the pictures show the subject alone.\n"
        : "The body follows this plan, floor by floor; the \"picture\" says that posture in its own words, near its start, and fits the action to it" + (people > 1 ? ": one of the people has it, each of the others another one" : "") + ". "
        + "Nobody poses, nobody looks at the camera, and nobody simply stands. Only " + (story ? "the story or " : "") + "the player's own words can ask for another posture.\n"
        + string.Concat(Enumerable.Range(1, LadderMath.Stages).Select(s => "Floor " + s + ": " + PostureOf(twist, s) + ".\n"));

    private const string SpotsPlan =
        "Then give \"places\": 15 different spots inside that same place, a few English words each, one per floor in order, from its plainest corner to its most impressive view. Even a small place has 15: in a doorway, at a window, on a step, under a table, against a wall, behind a piece of furniture, up high, on the floor, at the far end, seen through an opening, seen from above; "
        + "each one names other things than the others. Each stage repeats its own as \"spot\", and its \"picture\" happens there, seen with that spot's own things.\nThen give \"moments\": 15 different things the subject does or becomes, a few English words each, one per floor in order, each going further than the one before, never the same verb nor the same object twice. Each stage repeats its own as \"moment\", and its \"picture\" shows it.\n";
    private const string SpotSaid = " AND the spot of that place where it happens, with real background details of that place.\n";

    // Told about « 15 floors », the AI called the pictures « Troisième étage ».
    private const string NameRule = "A \"name\" is the title of its picture alone, in 3 to 8 French words. Ask yourself what the subject is doing there, which role or trade that gives them (guessed from the action, the objects and the setting) and which room or place it is: the title says that ROLE, then that PLACE by its name, like « La cuisinière dans l'arrière-cuisine » or « La mécanicienne sous le hangar ». Objects only help to guess, they are never the title (« Une cuillère près de la fenêtre »). A thing has no trade: say what it is or does, then where. Never a mood, a feeling nor an idea (« Concentration », « Première course »), never where it comes in the series. No number, no rank, and never the words étage, niveau, palier, étape, floor nor stage.\n";

    private const string FloorWords = @"(?:(?:premi(?:er|[èe]re)|seconde?|derni(?:er|[èe]re)|\p{L}+i[èe]me|\d+\s?(?:er|[èe]re|nde?|i?[èe]me|e|è)?|[ivx]+e?)\s+(?:[ée]tage|niveau|palier|[ée]tape|floor|stage)|(?:[ée]tage|niveau|palier|[ée]tape|floor|stage)\s*(?:n°\s*)?(?:\d+|[ivx]+|un|deux|trois|quatre|cinq|six|sept|huit|neuf|dix|onze|douze|treize|quatorze|quinze))(?!\p{L})";

    /// <summary>A picture's title without the floor's number the AI put in it: « Troisième étage : la taverne » → « La taverne ». With nothing
    /// else in it, who or what the game is about (`text`: its subject). Also said when reading the titles written before.</summary>
    public static string StageName(string name, string text)
    {
        const System.Text.RegularExpressions.RegexOptions any = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        var all = name.Trim();
        var rest = System.Text.RegularExpressions.Regex.Replace(all, "^(?:au |le |la |l['’])?" + FloorWords, "", any);
        if (rest == all) rest = System.Text.RegularExpressions.Regex.Replace(all, @"[\s,:(–—·-]+(?:au |le |la |l['’])?" + FloorWords + @"[\s).]*$", "", any);
        if (rest == all) return all;
        rest = rest.Trim(' ', ',', ':', '.', '(', ')', '–', '—', '-', '·');
        foreach (var (from, to) in OfWords)
            if (rest.StartsWith(from, StringComparison.OrdinalIgnoreCase)) { rest = to + rest[from.Length..]; break; }
        if (rest.Length == 0) return Untitled(text) is { Length: > 0 } who ? who : all;
        return char.ToUpperInvariant(rest[0]) + Short(rest, 60)[1..];
    }

    // What stands for a title until the AI writes one: who the game shows, else the start of its sentence.
    private static string Untitled(string text)
    {
        var people = LadderCriteria.People(text);
        var who = people.Count == 1 && LadderCriteria.CharacterOf(people[0]) is { Length: > 0 } name ? name : LadderCriteria.Split(text).Subject.Split(',')[0].Trim();
        return who.Length == 0 ? "" : char.ToUpperInvariant(who[0]) + Short(who, 60)[1..];
    }

    // Told by a title's words: « sur les toits », « au bord du lac »; not « au repos » nor « sous pression ».
    private static readonly System.Text.RegularExpressions.Regex PlaceWords = new(
        @"(?<!\p{L})(?:dans|sur|sous|devant|derrière|près|entre|contre|chez|parmi|vers|depuis|jusqu|autour|au[- ]dessus|au[- ]dessous|le long|face|à la|aux?|à l(?=['’]))(?!\p{L})(?!['’](?:aise|écoute|affût|attaque|aube)(?!\p{L})|\s+(?:repos|travail|calme|combat|réveil|tension|pression|la défensive|le qui-vive|l['’](?:effort|élan|attente|action)))",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Whether a title says where its picture happens.</summary>
    public static bool SaysPlace(string name) => PlaceWords.IsMatch(name);

    /// <summary>A picture whose title does not say what is seen: only a floor's number (<see cref="StageName"/>), who it shows, or a word without any
    /// place (« Concentration »). One is asked with <see cref="TitlesQuestion"/>.</summary>
    public static bool NeedsTitle(string name, string text) => !SaysPlace(StageName(name, text)) || Untitled(text) is { Length: > 0 } who && string.Equals(StageName(name, text), who, StringComparison.OrdinalIgnoreCase);

    public const int TitlesLength = 2400; // a role, a place and a title for each of 15 pictures

    /// <summary>Changed when titles are asked for in another way: those of the games made before <see cref="TitleRuleSince"/> are then written again, once.</summary>
    public const int TitleRule = 1;
    public static readonly DateTime TitleRuleSince = new(2026, 12, 31);

    /// <summary>A title for each picture (`pictures`: the stages' sentences), written from what it shows, on its own: the role of the one it shows, then the room (« La cuisinière dans
    /// l'arrière-cuisine »), which the AI works out before the title. Asked together with the
    /// sentences, the AI sometimes only gave the floor's number. Read by <see cref="ParseTitles"/>.</summary>
    public static string TitlesQuestion(string text, IReadOnlyList<string> pictures, bool someone = true) =>
        "Voici " + pictures.Count + " images d'une même série, décrites en anglais. Leur sujet est toujours le même (décrit par le joueur) : « " + Clean(string.Join(", ", LadderCriteria.People(text).Prepend(LadderCriteria.Split(text).Subject))) + " ».\n"
        + (someone
            ? "Pour chacune, demande-toi trois choses, dans l'ordre :\n"
              + "1. « action » : que fait le sujet dans cette scène ? (quelques mots)\n"
              + "2. « role » : quel métier, quelle fonction ou quel rôle cela lui donne-t-il ici ? Devine-le d'après l'action, les objets et le décor : une cuillère à la main près d'une marmite, c'est une cuisinière ; un balai dans un couloir, une femme de ménage. "
              + "Toujours un nom qui existe vraiment en français (menuisière, serveuse, gardien), jamais un mot inventé ni tiré du verbe (« la courante », « la perchée »). Si la scène ne montre aucun métier, un rôle connu de tous qui va avec : voyageuse, exploratrice, gardienne, alpiniste, danseuse, prisonnière, guerrière, reine. Accorde-le avec le sujet : au masculin pour un homme, au féminin pour une femme.\n"
              + "3. « lieu » : dans quelle pièce ou quel endroit est-ce ? Donne son vrai nom (la cuisine, l'atelier, la bibliothèque), pas un meuble ni un bout de décor.\n"
              + "Puis « titre » : un titre français de 3 à 8 mots qui dit ce RÔLE et ce LIEU, simplement, comme on le dirait à voix haute. Il commence par le rôle, et le lieu vient après « dans », « sur », « à », « sous », « devant » ou « derrière ». Les objets servent à deviner, ils ne sont pas le titre (interdit : « Une cuillère près de la fenêtre »). Ne parle pas de la tenue ni du corps. "
            : "Pour chacune, demande-toi deux choses, dans l'ordre :\n"
              + "1. « action » : que fait le sujet, ou que lui arrive-t-il ? (quelques mots)\n"
              + "2. « lieu » : dans quelle pièce ou quel endroit est-ce ? Donne son vrai nom (la cour, la place, la chapelle).\n"
              + "Puis « titre » : un titre français de 3 à 8 mots. Le sujet est une chose, une plante ou un animal, il n'a pas de métier : le titre commence par son nom, dit ce qu'il fait, puis le lieu, après « dans », « sur », « à », « sous », « devant » ou « derrière » (« La barque échouée sur la grève »). ")
        + (LadderCriteria.PlaceOf(text) is { Length: > 0 } place ? "Toutes se passent ici : « " + Clean(place) + " » ; le lieu est donc une pièce ou un coin qui existe dans cet endroit-là. " : "")
        + "Jamais une ambiance, une émotion ni une idée (interdits : « Concentration », « Le calme avant la tempête »). "
        + (someone ? "Tout le monde sait déjà qui est représenté : jamais son nom ni sa description. " : "") + "Jamais de numéro, de rang ni d'étage dans un titre.\n"
        + (someone ? "Exemples : « La cuisinière dans l'arrière-cuisine » ; « La mécanicienne sous le hangar » ; « Le sonneur dans son clocher »\n" : "")
        + "Les images :\n"
        + string.Join("\n", pictures.Select((p, i) => (i + 1) + ". " + SceneOf(p)))
        + "\nLes titres sont tous différents (deux images avec le même rôle ne sont pas au même endroit), ne reprennent pas les exemples et sont entièrement en français : aucun mot anglais. Réponds seulement avec le JSON, chaque image sous son numéro, sans en oublier : {" + string.Join(",", pictures.Select((_, i) => "\"" + (i + 1) + "\":{\"action\":\"…\"," + (someone ? "\"role\":\"…\"," : "") + "\"lieu\":\"…\",\"titre\":\"…\"}")) + "}";

    /// <summary>The titles of an answer to <see cref="TitlesQuestion"/>; "" for one forgotten, said twice or that still says nothing of its picture. Null when there is none at all.</summary>
    public static List<string>? ParseTitles(string answer, int count, string text)
    {
        if (Json(answer) is not { } root) return null;
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var titles = Enumerable.Range(1, count).Select(i =>
        {
            var key = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var title = Clean(root.TryGetProperty(key, out var one) && one.ValueKind == JsonValueKind.Object ? Text(one, "titre") : Text(root, key)).Trim('«', '»', ' ', '\u00A0', '.', '…');
            return title.Length == 0 || NeedsTitle(title, text) || !said.Add(title) ? "" : Whole(StageName(title, text), 60);
        }).ToList();
        return titles.Any(t => t.Length > 0) ? titles : null;
    }

    // What follows the place after a comma is left out (« Halte sur le pont, lanternes en vol »); a title too long stops at a word, never inside one.
    private static string Whole(string title, int max)
    {
        if (title.IndexOf(',') is var comma and > 0 && SaysPlace(title[..comma])) title = title[..comma];
        if (title.Length <= max) return title;
        var at = title.LastIndexOf(' ', max);
        return at <= 0 ? Short(title, max) : System.Text.RegularExpressions.Regex.Replace(title[..at], @"(?:[\s,]+(?:en|et|avec|de|du|des|la|le|les|un|une|à|au|aux|sur|sous|dans))+$", "");
    }

    private static readonly (string From, string To)[] OfWords = [("de la ", "la "), ("de l’", "l’"), ("de l'", "l'"), ("du ", "le "), ("des ", "les "), ("de ", ""), ("d’", ""), ("d'", "")];

    private const string PlacesPlan =
        "Before the stages, give \"places\": 15 different places of a few English words, one per floor in order, from the most modest to the most grandiose, no two alike; "
        + "each floor's picture happens in its own place.\n";

    private static string StagesFormat(List<(string From, string To)> criteria, bool places, int people, bool placed) =>
        "Answer with JSON only, no other text: {" + (placed ? "\"place\":\"...\"," : "") + "\"scene\":\"...\"," + (criteria.Count == 0 ? "" : "\"evolution\":[" + string.Join(",", criteria.Select(c => "{\"about\":\"" + Clean(c.From) + " → " + Clean(c.To) + "\"," + string.Join(",", CriteriaStates.Select(k => "\"" + k + "\":\"" + (people == 0 ? "" : They(people) + " ") + "...\"")) + "}")) + "]," + (criteria.Count < 2 ? "" : "\"together\":{" + string.Join(",", CriteriaStates.Select(k => "\"" + k + "\":\"" + (people == 0 ? "" : They(people) + " ") + "...\"")) + "},")) + (places ? "\"places\":[\"...\",\"...\"]," + (placed ? "\"moments\":[\"...\",\"...\"]," : "") : "")
        + "\"stages\":[{\"name\":\"nom en français\"," + (placed && places ? "\"spot\":\"...\",\"moment\":\"...\"," : "") + "\"picture\":\"" + (people == 0 ? "" : They(people) + " ") + "...\"}]}";

    /// <summary>`text` = the game's Subject, with its criteria (<see cref="LadderCriteria"/>); `someone`: <see cref="HasSomeone"/>.</summary>
    public static string RunStagesQuestion(string text, int twist, bool? someone = null)
    {
        var (subject, criteria) = LadderCriteria.Split(text);
        var t = Twists[Math.Clamp(twist, 0, Twists.Length - 1)];
        var place = LadderCriteria.PlaceOf(text);
        return "You design the 15 floors of one run of a roguelike game. The player described its subject (in French): \"" + Clean(subject) + "\".\n"
            + PlaceRule(place) + (place.Length > 0 ? "" : "This run's twist: everything happens " + t.Words + ". Every stage follows this twist.\n")
            + "Write the 15 stages of this same subject, from the humblest, smallest and simplest (stage 1) to the most grand and legendary (stage 15). "
            + "Each stage must clearly outdo the one before it. It is always the same subject transforming itself, never another main subject; when the player describes several people, the subject is all of them: they are all seen in every picture, doing something together. Show it in a different pose, action or moment at every stage.\n"
            + "For each stage give \"name\": a French title (3 to 8 words); \"picture\": one concrete English sentence for an image generator "
            + "of at most 40 words " + (LadderCriteria.People(text).Count == 0 ? "describing the subject at this stage (shape, size, materials, details)" : "saying what they do at this stage (pose, action, power)") + (place.Length > 0 ? SpotSaid : " AND the place around it: a setting that fits this stage and "
            + "grows with it (from a modest place at stage 1 to a grandiose one at stage 15), with real background details.\n")
            + RichnessPlan(place.Length > 0) + (place.Length > 0 ? SpotsPlan : PlacesPlan) + CriteriaPlan(criteria)
            + PeoplePlan(LadderCriteria.People(text).Count, place.Length > 0, someone) + PosturePlan(LadderCriteria.People(text).Count, twist, false, someone)
            + "Every person is an adult, of the same age in every picture: growing means power, skill or wealth, never growing up; never call them young, small, short or a child, never compare their sizes.\n"
            + "Never reuse the " + (place.Length > 0 ? "spot" : "place") + ", the action nor the main object of an earlier floor. Every \"name\" is in French, and no two floors have the same name.\n"
            + "Also give \"scene\": the look shared by every picture, in a few English words. When the player's description names an art style or a medium, it is that one. Otherwise it is exactly \"" + PlainLook + "\". Never a background, a light nor a mood.\n"
            + NameRule + StagesFormat(criteria, true, LadderCriteria.People(text).Count, place.Length > 0);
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
    /// so the steps are paced over the whole run. The story keeps its own places (the twist only shuffles the postures). Same answer as
    /// <see cref="RunStagesQuestion"/> (read by <see cref="ParseRunStages"/>).</summary>
    public static string StoryStagesQuestion(string text, RunStory story, int twist, bool? someone = null)
    {
        var (subject, criteria) = LadderCriteria.Split(text);
        var place = LadderCriteria.PlaceOf(text);
        var plan = string.Join("\n", Enumerable.Range(1, LadderMath.Stages).Select(s => "Floor " + s + ": " + StoryBeat(story, s) + "."));
        return "You design the 15 floors of one run of a game: one story told in 15 pictures, one per floor. The player described it (in French): \"" + Clean(subject) + "\".\n"
            + (story.Setting.Length > 0 ? "Setting and subject: " + story.Setting + "\n" : "")
            + PlaceRule(place)
            + "The story's steps, in order:\n" + string.Join("\n", story.Steps.Select((s, i) => (i + 1) + ". " + s)) + "\n"
            + "The steps are spread out over the whole run, slowly at first and faster near the end; the last step is for floor 15 alone. Follow this plan exactly, "
            + "floor by floor: every picture goes further than the one before, never jumping ahead of its floor's place in the plan and never going back. "
            + "Between two steps, show the gradual moments in between.\n"
            + plan + "\n"
            + "It is always the same subject (same person or thing, same look) in every picture, never another main subject; when the player describes several people, they are all seen in every picture, doing something together.\n"
            + "Two floors in a row must never look alike: at every floor change the pose and the action, the camera angle or distance, and the spot in the place "
            + (place.Length > 0 ? "(never another place)" : "(or the place itself when the story allows it)") + ", even where the story only moves a little. Every floor gets its own name, never the name of another floor with a word changed.\n"
            + "A floor's name says the subject's role in its picture and the place, never where the floor sits in the plan: "
            + "no words like first, halfway, almost, just after, start, step, nor their French versions (premier, à moitié, presque, début, étape).\n"
            + "For each floor give \"name\": a French title (3 to 8 words); \"picture\": one concrete English sentence for an image generator "
            + "of at most 40 words " + (LadderCriteria.People(text).Count == 0 ? "describing the subject at this moment (look, clothes, expression, pose, action)" : "saying what they do at this moment (pose, action)") + (place.Length > 0 ? SpotSaid : " AND the place around it, with real background details.\n")
            + RichnessPlan(place.Length > 0) + CriteriaPlan(criteria)
            + PeoplePlan(LadderCriteria.People(text).Count, place.Length > 0, someone) + PosturePlan(LadderCriteria.People(text).Count, twist, true, someone)
            + "Every person is an adult, of the same age in every picture: growing means power, skill or wealth, never growing up; never call them young, small, short or a child, never compare their sizes.\n"
            + "Never reuse the " + (place.Length > 0 ? "spot" : "place") + ", the action nor the main object of an earlier floor. Every \"name\" is in French, and no two floors have the same name.\n"
            + "Also give \"scene\": the look shared by every picture, in a few English words. When the player's description names an art style or a medium, it is that one. Otherwise it is exactly \"" + PlainLook + "\". Never a background, a light nor a mood.\n"
            + NameRule + StagesFormat(criteria, false, LadderCriteria.People(text).Count, place.Length > 0);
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
    /// <see cref="RunEnemies"/>); the shared scene goes into stage 1's picture. Null when unreadable or short,
    /// or when a criterion of the game's subject (`text`) came without its states.</summary>
    public static List<(string Name, string Picture, string Enemies)>? ParseRunStages(string answer, int twist, int run, string text = "")
    {
        if (Json(answer) is not { } root) return null;
        var scene = Short(Text(root, "scene"), 300);
        if (!root.TryGetProperty("stages", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        // The player's description of the subject, first in every picture (their own words when the translation is missing).
        var people = LadderCriteria.People(text);
        var same = Same(people);
        var known = people.Count == 1 ? English(LadderCriteria.CharacterOf(people[0])) : "";
        // The place as the AI said it once in English, or in the player's own words.
        var place = LadderCriteria.PlaceOf(text) is { Length: > 0 } chosen ? Short(Clean(Text(root, "place")), 300) is { Length: > 0 } told ? told : Clean(chosen) : "";
        // What never changes, as WithFixedSaid left it in the subject.
        var kept = Clean(LadderCriteria.FixedOf(text));
        // The mood is the code's too: told to the AI, « winter » froze the place itself.
        if (place.Length > 0) place = place.TrimEnd('.') + ", " + Moods[Math.Clamp(twist, 0, Moods.Length - 1)];
        var criteria = LadderCriteria.Split(text).Criteria.Count;
        var evolution = Evolution(root).Take(criteria).ToList();
        if (evolution.Count < criteria) return null;
        // Several criteria: the sentences that show them all at once, never one after the other.
        if (criteria > 1)
        {
            if (!root.TryGetProperty("together", out var all) || States(all, 400) is not { } together) return null;
            evolution = [together];
        }
        var stages = new List<(string, string, string)>();
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var name = Text(e, "name");
            var picture = Text(e, "picture");
            if (name.Length == 0 || picture.Length == 0) continue;
            picture = Short(picture, 500);
            // The criteria's states at this floor, said by the code: never ahead, never forgotten.
            foreach (var states in evolution) picture = picture.TrimEnd('.') + ". " + states[CriteriaState(stages.Count + 1)];
            // Left as « this person », a known character was drawn as anybody: said by name instead.
            if (known.Length > 0) picture = picture.Replace(They(1), known, StringComparison.OrdinalIgnoreCase);
            if (kept.Length > 0) picture = picture.TrimEnd('.') + FixedSaid + kept.TrimEnd('.');
            if (place.Length > 0) picture = picture.TrimEnd('.') + PlaceSaid + place.TrimEnd('.');
            if (same.Length > 0) picture = same + SceneMark + picture;
            stages.Add((Short(StageName(name, text), 60), picture, RunEnemies(twist, run, stages.Count + 1)));
            if (stages.Count == LadderMath.Stages) break;
        }
        if (stages.Count < LadderMath.Stages) return null;
        if (scene.Length > 0) for (var i = 0; i < stages.Count; i++) stages[i] = (stages[i].Item1, stages[i].Item2.TrimEnd('.') + LookMark + scene, stages[i].Item3);
        return stages;
    }

    private const string Several = "Exactly "; // how the pictures of several people start
    private const string One = "One grown adult, "; // and of one
    private const string PlaceSaid = ". Place: "; // before the place the player chose
    private const string FixedSaid = ". Exact details: "; // before what never changes
    private const string SceneMark = ". Scene: "; // between the people and what happens
    private const string LookMark = ". Look: "; // before the look shared by every picture

    public const int LotTitlesLength = 400;

    /// <summary>« La vente aux enchères »: a title for each lot, in the order of the sale, about the subject (`text`: the game's) as its picture shows it
    /// (`pictures`: the stages' sentences). The ranks are not told to the AI.</summary>
    public static string LotTitlesQuestion(string text, IReadOnlyList<string> pictures) =>
        "Six tableaux sont cachés sous un voile. Leur sujet principal est toujours le même (décrit par le joueur) : « " + Clean(string.Join(", ", LadderCriteria.People(text).Prepend(LadderCriteria.Split(text).Subject))) + " ».\n"
        + "Pour chacun, écris un titre français de 3 à 7 mots qui parle de CE sujet principal : ce qu'il fait, ce qu'il porte, son expression ou son allure dans cette image. Jamais un titre sur un animal, un objet, une autre personne ou le décor : ils peuvent seulement accompagner le sujet.\n"
        + "Le titre donne très envie de soulever le voile : il montre un détail vrai de l'image et tait le reste. Ton joueur, un peu insolent, jamais de blague absurde. Les images sont décrites en anglais : traduis tout, aucun mot anglais dans un titre. Jamais un nom propre, jamais dire si l'image est simple ou grandiose.\n"
        + "Exemples pour « une chevalière » : « Elle a gardé l'armure, pas le casque » ; « Une chevalière qui ne baisse pas les yeux » ; « Trempée, mais toujours debout »\n"
        + "Les images :\n"
        + string.Join("\n", pictures.Select((p, i) => (i + 1) + ". " + SceneOf(p)))
        + "\nLes six titres sont tous différents et ne commencent pas tous pareil. Réponds seulement avec le JSON, dans le même ordre : {\"titles\":[\"…\",\"…\",\"…\",\"…\",\"…\",\"…\"]}";

    /// <summary>The titles of an answer to <see cref="LotTitlesQuestion"/>, null unless there is one for each lot.</summary>
    public static List<string>? ParseLotTitles(string answer, int lots)
    {
        if (Json(answer) is not { } root || !root.TryGetProperty("titles", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var titles = list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? Short(Clean(e.GetString() ?? "").Trim('«', '»', ' ', '\u00A0', '.', '['), 80) : "").ToList();
        return titles.Count == lots && titles.All(t => t.Length > 0) ? titles : null;
    }

    /// <summary>The stages of a sale with its lots' titles, kept in Enemies (a sale has no enemies).</summary>
    public static List<(string Name, string Picture, string Enemies)> WithLotTitles(List<(string Name, string Picture, string Enemies)> stages, IReadOnlyList<int> lots, IReadOnlyList<string> titles) =>
        stages.Select((s, i) => lots.ToList().IndexOf(i + 1) is var lot and >= 0 ? (s.Name, s.Picture, titles[lot]) : s).ToList();

    /// <summary>The title kept in a stage's Enemies; "" when it holds enemies (a sale written before the titles).</summary>
    public static string LotTitle(string enemies) => enemies.StartsWith('[') ? "" : enemies;

    // What happens in a picture's sentence: without who is in it (the same in every lot) nor the look they all share.
    private static string SceneOf(string picture)
    {
        var at = picture.IndexOf(SceneMark, StringComparison.Ordinal);
        if (at >= 0) picture = picture[(at + SceneMark.Length)..];
        var look = picture.LastIndexOf(LookMark, StringComparison.Ordinal);
        if (look > 0) picture = picture[..look];
        var place = picture.LastIndexOf(PlaceSaid, StringComparison.Ordinal);
        if (place > 0) picture = picture[..place];
        var kept = picture.LastIndexOf(FixedSaid, StringComparison.Ordinal);
        return Clean(kept > 0 ? picture[..kept] : picture);
    }

    public const int NamesLength = 200;

    /// <summary>Asked first when the player describes nobody: who their sentence calls by name (with the others beside them). A
    /// question of its own, with examples: asked inside another one, the AI found nobody.</summary>
    public static string NamesQuestion(string text) =>
        "Trouve les noms propres de personnages ou de personnes dans cette phrase : « " + Clean(LadderCriteria.Split(text).Subject) + " ».\n"
        + "Exemples : « Lara Croft qui explore » → {\"names\":[\"Lara Croft from Tomb Raider\"]} ; « une sorcière dans la forêt » → {\"names\":[]} ; "
        + "« geralt et ciri au marché » → {\"names\":[\"Geralt from The Witcher\",\"Ciri from The Witcher\"]} ; « un château de sable » → {\"names\":[]} ; "
        + "« Zelda et un chevalier blond » → {\"names\":[\"Zelda from The Legend of Zelda\",\"un chevalier blond\"]} ; « une fée et un chevalier » → {\"names\":[]}\n"
        + "Réponds seulement avec le JSON.";

    /// <summary>The game's Subject for the stages question and its answer: when the player describes nobody but the sentence
    /// names someone (« Tracer d'Overwatch »), they are added as its people, from the answer to <see cref="NamesQuestion"/>. Left to the
    /// AI that writes the floors, the name was lost (« an adult figure ») and every picture drew someone else.</summary>
    public static string WithNamed(string text, string answer)
    {
        if (LadderCriteria.People(text).Count > 0 || Json(answer) is not { } root) return text;
        var (subject, criteria) = LadderCriteria.Split(text);
        return Who(root, subject) is { Count: > 0 } who ? LadderCriteria.WithSame(LadderCriteria.Join(subject, criteria, [.. who]), text) : text;
    }

    public const int SomeoneLength = 60;

    /// <summary>Asked when nobody is described nor named: is there anybody in the player's sentence? See <see cref="HasSomeone"/>.</summary>
    public static string SomeoneQuestion(string text) =>
        "Y a-t-il des personnes dans ce que décrit cette phrase : « " + Clean(LadderCriteria.Split(text).Subject) + " » ? Une personne, un métier, un groupe de gens ou un personnage au corps humain comptent. Une chose, une plante, un animal, un monstre ou un lieu ne comptent pas.\n"
        + "Exemples : « une sorcière dans la forêt » → {\"someone\":true} ; « un château de sable » → {\"someone\":false} ; « des musiciens de rue » → {\"someone\":true} ; « un chat sur un toit » → {\"someone\":false} ; "
        + "« deux rivales » → {\"someone\":true} ; « une fusée » → {\"someone\":false}\n"
        + "Réponds seulement avec le JSON.";

    /// <summary>Whether the player's sentence has a person in it, from the answer to <see cref="SomeoneQuestion"/>; null when it does not say.</summary>
    public static bool? HasSomeone(string answer) =>
        Json(answer) is { } root && root.TryGetProperty("someone", out var one) && one.ValueKind is JsonValueKind.True or JsonValueKind.False ? one.GetBoolean() : null;

    // A name that is not in the sentence is left out.
    private static List<string> Who(JsonElement root, string subject)
    {
        if (!root.TryGetProperty("names", out var who) || who.ValueKind != JsonValueKind.Array) return [];
        return who.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => Short(Clean(e.GetString() ?? ""), 120))
            .Where(n => n.Split([' ', ',', '(', ')', '\'', '’'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.Length > 2) is { } first && subject.Contains(first, StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Contains(" from ", StringComparison.Ordinal) ? LadderCriteria.PersonOf([], "", n) : n).Take(LadderCriteria.MaxPeople).ToList();
    }

    // « Tracer d'Overwatch » → « Tracer from Overwatch »: in French, a plain scene could turn the character into somebody else.
    private static string English(string character) =>
        System.Text.RegularExpressions.Regex.Match(character, @"^(.+?) (?:de la |de l['’]|du |des |de |d['’])(.+)$") is { Success: true } m ? m.Groups[1].Value + " from " + m.Groups[2].Value : character;

    // A known character is said by name, as the player wrote it too (« Jeanne d'Arc »), then the player's other words about them.
    private static string Said(string person) => LadderCriteria.CharacterOf(person) is { Length: > 0 } name
        ? English(name) + (English(name) == name ? "" : " (" + name + ")") + ", an adult, instantly recognizable, with the true gender, face and hair of this character" + (person.IndexOf(',') is var at and > 0 ? person[at..] : "") : person;

    // The people as said in every picture, in the player's words (the image generator reads French); several each keep their
    // side, so that their looks do not mix.
    private static string Same(List<string> people)
    {
        if (people.Count == 0) return "";
        var all = people.Select(p => Short(Clean(Said(p)), 400).TrimEnd('.')).ToList();
        return all.Count == 1 ? (LadderCriteria.CharacterOf(people[0]).Length > 0 ? all[0] : One + all[0]) : Several + (all.Count == 2 ? "two" : "three") + " grown adults of about the same height, all clearly seen, their looks never mixed. On the left, " + all[0]
            + (all.Count == 3 ? ". In the middle, " + all[1] : "") + ". On the right, " + all[^1];
    }

    // The answer's "evolution": one object of states per criterion; one without all its states is left out.
    private static List<List<string>> Evolution(JsonElement root)
    {
        var kept = new List<List<string>>();
        if (!root.TryGetProperty("evolution", out var all) || all.ValueKind != JsonValueKind.Array) return kept;
        foreach (var one in all.EnumerateArray())
            if (States(one, 200) is { } states) kept.Add(states);
        return kept;
    }

    // The six states of one object of the answer, or null when one is missing.
    private static List<string>? States(JsonElement one, int length)
    {
        if (one.ValueKind != JsonValueKind.Object) return null;
        var states = CriteriaStates.Select(k => Short(Clean(Text(one, k)), length)).ToList();
        return states.All(s => s.Length > 0) ? states : null;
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

    /// <summary>Where the camera is for the pictures of the ranks D, C and B, told first to the image generator: said at the end of a long
    /// sentence it was forgotten, and everybody stood facing the camera.</summary>
    public static readonly string[] Framings =
    [
        "seen exactly from the side, in profile, at eye level, a few steps away",
        "seen from above, the camera held high and pointing down",
        "very close, filling the frame and cut off by its edges",
        "seen from knee height, the camera tilted up a little",
        "seen from three quarters behind",
        "seen past something blurred close to the lens, off to one side of the frame",
        "far on the right of the frame, a lot of empty room on the left",
        "the camera resting on the ground, looking up",
        "medium distance, the frame clearly tilted, taken while walking past",
        "three-quarter view from the left, seen from a few steps higher",
        "low on the left of the frame, seen at an angle from the right, partly cut off by the edge",
    ];

    /// <summary>And for the ranks A and S: the whole scene is always in the frame.</summary>
    public static readonly string[] WideFramings =
    [
        "wide view from far across the place, everything around visible",
        "wide view from high up, looking down over the whole place",
        "wide view from the ground, large things close to the lens in front",
        "wide view from the side, the subject on the left and the place opening far behind on the right",
        "wide view from a corner, the lines of the place running away diagonally",
        "wide tilted view caught in the middle of a movement",
        "wide view through things close to the lens, the subject on the right in the middle distance",
    ];

    // The framings that would hide a face, said for someone, then for several people.
    private const int Close = 2, Behind = 4, Cut = 10;

    /// <summary>The camera of a stage, never twice in a run: the ranks A and S always see wide, the others never the whole place.</summary>
    public static string FramingOf(int run, int stage) => RankOf(stage) < 3
        ? Framings[NearFraming(run, stage)]
        : WideFramings[(int)(((long)run * 3 + (long)stage * 2) % WideFramings.Length)];

    private static int NearFraming(int run, int stage) => (int)(((long)run * 5 + (long)stage * 4) % Framings.Length);

    // The same with every face in it: somebody described by the player, or several people.
    private static string FramingFor(string picture, int run, int stage)
    {
        var (several, someone) = (picture.StartsWith(Several, StringComparison.Ordinal), picture.Contains(SceneMark, StringComparison.Ordinal));
        if (!several && !someone) return FramingOf(run, stage);
        var near = RankOf(stage) < 3 ? NearFraming(run, stage) : -1;
        if (several)
            return near switch
            {
                Close => "close on the group, everyone in the frame",
                Behind => "the group seen from the side, turned toward each other",
                Cut => "the group low in the frame, seen at an angle from the right",
                _ => FramingOf(run, stage),
            } + ", every face visible";
        return near switch
        {
            Close => "very close, the face and the shoulders filling the frame, off-centre",
            Behind => "seen from three quarters behind, the face turned back and visible",
            _ => FramingOf(run, stage) + ", the face visible",
        };
    }

    /// <summary>The look the AI gives when the player names no style.</summary>
    public const string PlainLook = "realistic photograph, true-to-life skin and materials";

    // What the image generator is told instead: with « realistic photograph » and the ranks' words, every picture looked made in a studio.
    private const string SnapshotFirst = "Ordinary unposed phone photo, ";
    private const string SnapshotLook = "an everyday snapshot taken in a hurry with a phone, only the light that is really there, off-centre and a little crooked, uneven exposure, slight grain and softness, "
        + "real skin with pores and small flaws, creased, worn and used materials, dull natural colours, unretouched";

    /// <summary>What each rank (D to S) becomes in an everyday photo: richer, never more polished.</summary>
    public static readonly string[] SnapshotWords =
    [
        "very plain, almost nothing around",
        "a few ordinary things around",
        "a lived-in background, the mood of that hour of the day",
        "a busy real scene, things lying in front and behind, something caught as it happens",
        "a huge real place full of things to notice near and far, impressive and yet simply seen by someone who was there",
    ];

    /// <summary>The prompt of a stage picture: generated fresh each time (no edit of the stage before, which kept the same pose and could come
    /// back unchanged), the run's camera for this stage first. `styled`: the player calls one of their own styles, which then decides the look.</summary>
    public static string RunPicturePrompt(string picture, int run, int stage, bool styled = false)
    {
        var (framing, said) = (FramingFor(picture, run, stage), picture.TrimEnd('.'));
        var everyday = !styled && said.EndsWith(LookMark + PlainLook, StringComparison.OrdinalIgnoreCase);
        if (everyday) said = said[..^PlainLook.Length] + SnapshotLook;
        return (everyday ? SnapshotFirst + framing : char.ToUpperInvariant(framing[0]) + framing[1..]) + ". " + said + ". "
            + (everyday ? SnapshotWords[RankOf(stage)] : Ranks[RankOf(stage)].Words) + ", no text, no letters.";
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
