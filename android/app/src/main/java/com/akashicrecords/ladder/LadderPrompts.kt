package com.akashicrecords.ladder

import org.json.JSONObject
import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min

/**
 * What the Ladder asks the AI and how its answers are read, pure (no I/O): the desktop's
 * src/AkashicRecords.Domain/LadderPrompts.cs word for word, so the PC and the phone send the same questions and read
 * answers the same way. Change both together.
 *
 * Work to do for a game (the phone through the compute box, see [LadderJobs]):
 *   stages  : ask([stagesQuestion], [ANSWER_LENGTH]) → [parseStages] → LadderStage rows 1..15
 *   tools   : ask([toolsQuestion], …) → [parseTools] → LadderTool rows of that tier (+ the proposed currency when the game has none)
 *   icon    : generate([iconPrompt], ICON_SIDE x ICON_SIDE) → stored at ICON_STORED_SIDE, LadderTool.IconPath
 *   picture : stage 1 = generate([firstPicturePrompt], PICTURE_SIDE x PICTURE_SIDE);
 *             stage k > 1 = edit of stage k-1's picture, engine "qwen", whole picture, keep_colors, prompt [editPrompt]
 * One retry when an answer cannot be read ([RETRY_SUFFIX]).
 */
object LadderPrompts {
    const val ANSWER_LENGTH = 1800
    const val PICTURE_SIDE = 1024
    const val ICON_SIDE = 512
    /** Icons are kept this size (JPEG). */
    const val ICON_STORED_SIDE = 192
    /** Added to a question asked a second time because its first answer could not be read (as the PC's LadderWorker). */
    const val RETRY_SUFFIX = "\nReply with one valid JSON object only, nothing before or after it."

    fun stagesQuestion(subject: String): String =
        "You design a series of 15 pictures of ONE single subject that evolves, for a game. The player described it (in French): \"" +
            clean(subject) + "\".\n" +
            "Write the 15 stages of this same subject, from the humblest, smallest and simplest (stage 1) to the most grand and legendary (stage 15). " +
            "Each stage must clearly outdo the one before it. It is always the same one subject transforming itself: never add a second subject, " +
            "never add people or objects around it, nothing accumulates.\n" +
            "For each stage give \"name\": a short French name (2 to 5 words), and \"picture\": one concrete English sentence describing how the " +
            "subject looks at this stage (shape, size, materials, details) for an image generator; never describe the background.\n" +
            "Also give \"scene\": one English sentence describing the fixed framing, simple background, lighting and art style shared by all pictures.\n" +
            "Answer with JSON only, no other text: {\"scene\":\"...\",\"stages\":[{\"name\":\"...\",\"picture\":\"...\"}]}"

    fun toolsQuestion(theme: String, tier: Int, earlier: List<String>, wantCurrency: Boolean): String {
        val b = StringBuilder()
        b.append("You design the tools of an idle game. Its theme (in French): \"").append(clean(theme)).append("\".\n")
        b.append("Write the next ").append(LadderMath.TIER_SIZE).append(" tools of the ladder (tier ").append(tier + 1).append("). ")
        if (earlier.isNotEmpty()) {
            b.append("The earlier tools, from weakest to strongest, are: ").append(earlier.joinToString(", ") { clean(it) }).append(". ")
                .append("Every new tool must be far more powerful than all of them. ")
        } else b.append("Start humble and small. ")
        b.append("Each tool must clearly outdo the one before it (humble to legendary). They must be real tools, instruments, machines, ")
            .append("vehicles or workplaces of the theme, things one works WITH: never people, animals, ingredients, products or results, and no repeats.\n")
        b.append("For each give \"name\": a short French name (1 to 4 words), and \"icon\": one English sentence describing a simple icon of it ")
            .append("(the single object, centered).\n")
        if (wantCurrency) b.append("Also give \"currency\": a short French plural noun for the game's money, fitting the theme.\n")
        b.append("Answer with JSON only, no other text: {")
        if (wantCurrency) b.append("\"currency\":\"...\",")
        b.append("\"tools\":[{\"name\":\"...\",\"icon\":\"...\"}]}")
        return b.toString()
    }

    fun firstPicturePrompt(firstPicture: String): String = firstPicture

    fun editPrompt(nextPicture: String): String =
        "Transform the subject into this: " + nextPicture.trimEnd('.') + ". It is the same subject, grown into its next stage. " +
            "Keep exactly the same framing, background, lighting and art style. Do not add any other subject."

    fun iconPrompt(name: String, icon: String): String =
        "A simple flat game icon: " + (if (icon.isNotEmpty()) icon.trimEnd('.') else name) +
            ". One single object, centered, bold clean shapes, soft colours, thick outline, plain light background, no text, no letters."

    /** The 15 stages (name, picture) from an answer, the shared scene put into stage 1's picture; null when it cannot
     *  be read or has fewer than 15 usable stages. */
    fun parseStages(answer: String): List<Pair<String, String>>? {
        val root = json(answer) ?: return null
        val scene = text(root, "scene")
        val list = root.opt("stages") as? org.json.JSONArray ?: return null
        val stages = mutableListOf<Pair<String, String>>()
        for (i in 0 until list.length()) {
            val e = list.opt(i) as? JSONObject ?: continue
            val name = text(e, "name")
            val picture = text(e, "picture")
            if (name.isEmpty() || picture.isEmpty()) continue
            stages.add(short(name, 60) to short(picture, 400))
            if (stages.size == LadderMath.STAGES) break
        }
        if (stages.size < LadderMath.STAGES) return null
        if (scene.isNotEmpty()) stages[0] = stages[0].first to (stages[0].second.trimEnd('.') + ". " + short(scene, 300))
        return stages
    }

    /** A tier of tools (name, icon) and the proposed currency ("" if none); null when unreadable or short. */
    fun parseTools(answer: String): Pair<List<Pair<String, String>>, String>? {
        val root = json(answer) ?: return null
        val list = root.opt("tools") as? org.json.JSONArray ?: return null
        val tools = mutableListOf<Pair<String, String>>()
        val names = HashSet<String>()
        for (i in 0 until list.length()) {
            val e = list.opt(i) as? JSONObject ?: continue
            val name = text(e, "name")
            if (name.isEmpty() || !names.add(name.uppercase(java.util.Locale.ROOT))) continue
            tools.add(short(name, 40) to short(text(e, "icon"), 300))
            if (tools.size == LadderMath.TIER_SIZE) break
        }
        if (tools.size < LadderMath.TIER_SIZE) return null
        return tools to short(text(root, "currency"), 30)
    }

    // ================================================================ the roguelike (docs/ladder-rogue/RULES.md)
    //   run stages : ask(runStagesQuestion(subject, twist), RUN_ANSWER_LENGTH) → parseRunStages → LadderStage rows (Round = run)
    //   enemy      : generate(enemyPrompt(look), ENEMY_SIDE²) → LadderShot(round, enemyStage(floor, e))
    //   picture    : stage 1 generated, stage k an edit of k-1 (runEditPrompt) → LadderShot(round, k)
    //   weak points: see(picture, weakSpotQuestion(hint)) → parseBoxes → cleanZones → LadderShot.Zones

    const val RUN_ANSWER_LENGTH = 4000
    const val ENEMY_SIDE = 512

    /** A run's twist: (French name shown, English words for the AI). Rolled per run, so runs differ. */
    val TWISTS: Array<Pair<String, String>> = arrayOf(
        "Hiver" to "in deep winter, with snow, frost and icicles",
        "Automne" to "in autumn, with falling leaves and warm orange light",
        "Printemps" to "in spring, with blossoms, flowers and fresh green",
        "Été brûlant" to "in a scorching summer, with blazing sun and heat haze",
        "Nuit étoilée" to "at night under a starry sky, lit by lanterns",
        "Vapeur et laiton" to "in a steampunk world of brass, gears and steam",
        "Antiquité" to "in Greco-Roman antiquity, with marble, columns and laurels",
        "Moyen Âge" to "in the Middle Ages, with stone castles, banners and torches",
        "Futur lointain" to "in a far future, with sleek metal, neon and holograms",
        "Sous la mer" to "under the sea, with corals, bubbles and blue light",
        "Dans les nuages" to "high in the clouds, on floating islands",
        "Jungle" to "in a lush jungle, with giant leaves, vines and mist",
        "Désert" to "in a desert, with dunes, oases and golden light",
        "Japon d'Edo" to "in Edo-period Japan, with paper lanterns, wood and cherry trees",
        "Années folles" to "in the 1920s, art deco, gold and black lacquer",
        "Cristal" to "in a world of crystal and gemstones, glittering and translucent",
    )

    /** One rank of a run's pictures (as on the PC, Ranks): its letter, what the AI imagines, what the generator is told. */
    data class Rank(val letter: String, val scene: String, val words: String)

    val RANKS: Array<Rank> = arrayOf(
        Rank("D", "one subject in a simple pose, an almost bare place, no extra objects", "a very simple picture: simple pose, almost bare backdrop, flat even light, few details"),
        Rank("C", "a simple place with a few plain elements around the subject", "a simple setting with a few plain elements, soft ordinary light"),
        Rank("B", "a clear mood: one strong light, the hour or the weather, materials you can almost touch", "a strong mood: one striking light source, atmosphere, visible textures and materials, the background filled to the edges"),
        Rank("A", "a full scene: things in the foreground, an action, a background full of objects", "a full scene with a foreground, a middle ground and a background, contrasting lights, dynamic pose, many small details, the background filled to the edges"),
        Rank("S", "a grand spectacle: an immense place, several things happening near and far", "an epic wide composition: spectacular light, deep perspective, many things to discover near and far, extremely rich intricate detail everywhere"),
    )

    /** The rank (0 = D … 4 = S) of floor [stage] (1..15). */
    fun rankOf(stage: Int): Int = ((stage - 1) * RANKS.size / LadderMath.STAGES).coerceIn(0, RANKS.size - 1)

    /** What is left of each twist when the player chose the place (as on the PC, Moods). */
    val MOODS = listOf(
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
    )

    // The scenes that spoke of a place of their own, once the player chose it.
    private val PLACED_SCENES = listOf("one subject in a simple pose, a bare corner of the place, no extra objects", "a simple corner of the place with a few plain elements around the subject", "", "", "a grand spectacle: the place at its widest and most spectacular, several things happening near and far")

    private fun richnessPlan(placed: Boolean): String =
        "The pictures also get richer with the floors, whatever the subject; each \"picture\" sentence must follow this:\n" +
            RANKS.mapIndexed { i, r -> "Floors " + (i * 3 + 1) + " to " + (i * 3 + 3) + ": " + (if (placed && PLACED_SCENES[i].isNotEmpty()) PLACED_SCENES[i] else r.scene) + ".\n" }.joinToString("")

    /** The states of one criterion, from its start to its end, written once by the AI (as on the PC, CriteriaStates). */
    private val CRITERIA_STATES = listOf("start", "faint", "halfway", "closer", "almost", "end")

    /** The player's criteria, for the stages questions (as on the PC, CriteriaPlan); "" without any. */
    private fun criteriaPlan(criteria: List<Pair<String, String>>): String = if (criteria.isEmpty()) "" else
        "Apart from the floors, these things evolve during the run (the player's words, in French):\n" +
            criteria.mapIndexed { i, c -> "" + (i + 1) + ". from \"" + clean(c.first) + "\" to \"" + clean(c.second) + "\"\n" }.joinToString("") +
            "Give them first, in \"evolution\": one object per line above, in the same order, each with six short English phrases (at most 15 words) for an image generator: " +
            "\"start\" exactly the start; \"faint\" a first faint sign of the end; \"halfway\"; \"closer\" closer to the end; \"almost\" almost the end, held back a little; \"end\" exactly the end, at its fullest. " +
            "Each phrase says it as it is seen on the subject itself in the picture (a garment is worn, an expression is on the face), shows this one thing only, never the place, the light nor other objects, is complete on its own, never compares with another one, and is clearly different from the one before.\n" +
            // Said apart, two criteria about the same thing (a face, a garment) contradicted each other in the picture.
            (if (criteria.size < 2) "" else "These things happen at the same time and ADD UP: none replaces, hides, cancels nor softens another, even when they touch the same thing (the same face, the same garment). " +
                "So give \"together\" next: the same six moments, each one English sentence of at most 50 words that shows ALL " + criteria.size + " things at once at that moment, every one of them clearly visible, " +
                "as one picture that can exist. When two of them seem to exclude each other, say how both are seen at once; never drop one.\n") +
            "They are added to the pictures afterwards: a floor's \"name\" and \"picture\" never mention any of these things, not even in other words.\n"

    /** Which state (0 = the start … 5 = the end) a criterion shows at floor [stage] (as on the PC, CriteriaState). */
    fun criteriaState(stage: Int): Int = when {
        stage <= 3 -> 0
        stage <= 6 -> 1
        stage <= 9 -> 2
        stage <= 12 -> 3
        stage < LadderMath.STAGES -> 4
        else -> 5
    }

    /** The people the player describes are put by the code in every picture; the AI that writes the floors is only told that
     *  they exist (as on the PC, PeoplePlan). */
    private fun peoplePlan(people: Int, placed: Boolean, someone: Boolean?): String = if (people == 0 && someone == false)
        "The player's subject is not a person: every \"picture\" shows it whole, as the main thing. Nobody is added beside it, not even far away; only people of the player's own sentence can be there.\n"
    else if (people == 0)
        "A floor's \"picture\" never describes a person's face, hair, skin, age nor body, unless the player's sentence does. " + (if (placed) "When the player's sentence has a person in it, every \"picture\" calls them \"an adult ...\", never small nor young; without one, nobody is in the pictures.\n" else "It calls every person an adult (for example an adult witch).\n")
    else "The look of each person is written elsewhere and added to every picture afterwards. So each \"picture\" starts with \"" + they(people) + "\" and says only the place and what happens there: never who they are, never their clothes, hats, hair, face nor body, never that they look alike, never seen from behind.\n"

    private fun they(people: Int): String = if (people == 1) "This person" else "They"

    /** The player's place (LadderCriteria.placeOf): asked for once, then said by the code in every picture (as on the PC, PlaceRule). */
    private fun placeRule(place: String): String = if (place.isEmpty()) "" else
        "Everything happens in ONE place, or kind of place, chosen by the player (in French): \"" + clean(place) + "\". Every picture is there and nowhere else, whatever the stage and whatever the story: no other building, no other landscape, no travel. What grows is the action, the light and how much of this place is seen; it never becomes a better place.\n" +
            "Give \"place\" first: one English phrase of at most 25 words for an image generator, that names this place exactly and three to five things always seen there (walls, floor, furniture, view), faithful to the player's words, without its light, its weather nor its season. It is added to every picture afterwards: a floor's \"picture\" never repeats it.\n"

    const val FIXED_LENGTH = 200

    /** What never changes (LadderCriteria.fixedOf), worded once with its colours and shapes, in a question of its own (as on the PC, FixedQuestion). */
    fun fixedQuestion(text: String): String {
        val (subject, criteria) = LadderCriteria.split(text)
        return "The player of a game describes, in French, the pictures they want: \"" + clean(subject) + "\". These things must look exactly the same in every picture: \"" + clean(LadderCriteria.fixedOf(text)) + "\".\n" +
            "Give \"fixed\": one English phrase of at most 25 words for an image generator that names each of these things and its exact visible features (precise colour, shape, material), " +
            "faithful to the player's words, choosing one precise feature yourself where the player gives none. Only what is seen of these things: nothing about the rest of the subject, the place, the light nor the size." +
            (if (criteria.isEmpty()) "" else " What evolves (" + criteria.joinToString(" ; ") { "\"" + clean(it.first) + "\" to \"" + clean(it.second) + "\"" } + ") still evolves: say nothing about it.") +
            "\nExample: « les volets » of « une maison » → {\"fixed\":\"pale blue wooden shutters with peeling paint and black iron hinges\"}\nAnswer with JSON only."
    }

    /** The game's Subject with what never changes as the [answer] words it, in the player's own words when it cannot be read (as on the PC, WithFixedSaid). */
    fun withFixedSaid(text: String, answer: String): String {
        val said = json(answer)?.let { short(clean(text(it, "fixed")), 250) } ?: ""
        return if (said.isEmpty()) text else LadderCriteria.withFixed(text, said)
    }

    /** What a body does, one per floor (as on the PC, Postures). */
    val POSTURES: Array<String> = arrayOf(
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
    )

    /** The posture of floor [stage]: never twice in a run, in another order for each twist (as on the PC, PostureOf). */
    fun postureOf(twist: Int, stage: Int): String = POSTURES[((twist.toLong() * 3 + stage.toLong() * (2 * (twist % 8) + 1)) % POSTURES.size).toInt()]

    /** The floor-by-floor plan is only for a sentence that has [someone] in it (null = not known; as on the PC, PosturePlan). */
    private fun posturePlan(people: Int, twist: Int, story: Boolean, someone: Boolean?): String = if (people == 0 && someone == false) "" else if (people == 0 && someone == null)
        "When the player's sentence has a person in it, that person never poses, never looks at the camera and never simply stands: another posture at every floor (sitting, crouching, leaning, kneeling, walking past, reaching up, climbing, turning around, bent over something). When it has none, nobody is added: the pictures show the subject alone.\n"
    else
        "The body follows this plan, floor by floor; the \"picture\" says that posture in its own words, near its start, and fits the action to it" + (if (people > 1) ": one of the people has it, each of the others another one" else "") + ". " +
            "Nobody poses, nobody looks at the camera, and nobody simply stands. Only " + (if (story) "the story or " else "") + "the player's own words can ask for another posture.\n" +
            (1..LadderMath.STAGES).joinToString("") { "Floor " + it + ": " + postureOf(twist, it) + ".\n" }

    private const val SPOTS_PLAN =
        "Then give \"places\": 15 different spots inside that same place, a few English words each, one per floor in order, from its plainest corner to its most impressive view. Even a small place has 15: in a doorway, at a window, on a step, under a table, against a wall, behind a piece of furniture, up high, on the floor, at the far end, seen through an opening, seen from above; " +
            "each one names other things than the others. Each stage repeats its own as \"spot\", and its \"picture\" happens there, seen with that spot's own things.\nThen give \"moments\": 15 different things the subject does or becomes, a few English words each, one per floor in order, each going further than the one before, never the same verb nor the same object twice. Each stage repeats its own as \"moment\", and its \"picture\" shows it.\n"
    private const val SPOT_SAID = " AND the spot of that place where it happens, with real background details of that place.\n"

    // Told about « 15 floors », the AI called the pictures « Troisième étage ».
    private const val NAME_RULE = "A \"name\" is the title of its picture alone, in 3 to 8 French words. Ask yourself what the subject is doing there, which role or trade that gives them (guessed from the action, the objects and the setting) and which room or place it is: the title says that ROLE, then that PLACE by its name, like « La cuisinière dans l'arrière-cuisine » or « La mécanicienne sous le hangar ». Objects only help to guess, they are never the title (« Une cuillère près de la fenêtre »). A thing has no trade: say what it is or does, then where. Never a mood, a feeling nor an idea (« Concentration », « Première course »), never where it comes in the series. No number, no rank, and never the words étage, niveau, palier, étape, floor nor stage.\n"

    private const val FLOOR_WORDS = """(?:(?:premi(?:er|[èe]re)|seconde?|derni(?:er|[èe]re)|\p{L}+i[èe]me|\d+\s?(?:er|[èe]re|nde?|i?[èe]me|e|è)?|[ivx]+e?)\s+(?:[ée]tage|niveau|palier|[ée]tape|floor|stage)|(?:[ée]tage|niveau|palier|[ée]tape|floor|stage)\s*(?:n°\s*)?(?:\d+|[ivx]+|un|deux|trois|quatre|cinq|six|sept|huit|neuf|dix|onze|douze|treize|quatorze|quinze))(?!\p{L})"""
    private val FLOOR_FIRST = Regex("^(?:au |le |la |l['’])?$FLOOR_WORDS", RegexOption.IGNORE_CASE)
    private val FLOOR_LAST = Regex("""[\s,:(–—·-]+(?:au |le |la |l['’])?$FLOOR_WORDS[\s).]*$""", RegexOption.IGNORE_CASE)
    private val OF_WORDS = listOf("de la " to "la ", "de l’" to "l’", "de l'" to "l'", "du " to "le ", "des " to "les ", "de " to "", "d’" to "", "d'" to "")

    /** A picture's title without the floor's number the AI put in it (as on the PC, StageName): « Troisième étage : la taverne » → « La taverne ».
     *  With nothing else in it, who or what the game is about ([text]: its subject). Also said when reading the titles written before. */
    fun stageName(name: String, text: String): String {
        val all = name.trim()
        var rest = FLOOR_FIRST.replace(all, "")
        if (rest == all) rest = FLOOR_LAST.replace(all, "")
        if (rest == all) return all
        rest = rest.trim(' ', ',', ':', '.', '(', ')', '–', '—', '-', '·')
        OF_WORDS.firstOrNull { rest.startsWith(it.first, ignoreCase = true) }?.let { rest = it.second + rest.substring(it.first.length) }
        if (rest.isEmpty()) {
            val people = LadderCriteria.people(text)
            rest = (if (people.size == 1) LadderCriteria.characterOf(people[0]) else "").ifEmpty { LadderCriteria.split(text).first.substringBefore(',').trim() }
        }
        return if (rest.isEmpty()) all else rest.substring(0, 1).uppercase(java.util.Locale.ROOT) + short(rest, 60).substring(1)
    }

    private const val PLACES_PLAN =
        "Before the stages, give \"places\": 15 different places of a few English words, one per floor in order, from the most modest to the most grandiose, no two alike; " +
            "each floor's picture happens in its own place.\n"

    private fun stagesFormat(criteria: List<Pair<String, String>>, places: Boolean, people: Int, placed: Boolean): String =
        "Answer with JSON only, no other text: {" + (if (placed) "\"place\":\"...\"," else "") + "\"scene\":\"...\"," + (if (criteria.isEmpty()) "" else "\"evolution\":[" + criteria.joinToString(",") { c -> "{\"about\":\"" + clean(c.first) + " → " + clean(c.second) + "\"," + CRITERIA_STATES.joinToString(",") { "\"$it\":\"" + (if (people == 0) "" else they(people) + " ") + "...\"" } + "}" } + "]," + (if (criteria.size < 2) "" else "\"together\":{" + CRITERIA_STATES.joinToString(",") { "\"$it\":\"" + (if (people == 0) "" else they(people) + " ") + "...\"" } + "},")) + (if (places) "\"places\":[\"...\",\"...\"]," + (if (placed) "\"moments\":[\"...\",\"...\"]," else "") else "") +
            "\"stages\":[{\"name\":\"nom en français\"," + (if (placed && places) "\"spot\":\"...\",\"moment\":\"...\"," else "") + "\"picture\":\"" + (if (people == 0) "" else they(people) + " ") + "...\"}]}"

    /** [text] = the game's Subject, with its criteria ([LadderCriteria]). */
    fun runStagesQuestion(text: String, twist: Int, someone: Boolean? = null): String {
        val (subject, criteria) = LadderCriteria.split(text)
        val t = TWISTS[twist.coerceIn(0, TWISTS.size - 1)]
        val place = LadderCriteria.placeOf(text)
        val placed = place.isNotEmpty()
        return "You design the 15 floors of one run of a roguelike game. The player described its subject (in French): \"" + clean(subject) + "\".\n" +
            placeRule(place) + (if (placed) "" else "This run's twist: everything happens " + t.second + ". Every stage follows this twist.\n") +
            "Write the 15 stages of this same subject, from the humblest, smallest and simplest (stage 1) to the most grand and legendary (stage 15). " +
            "Each stage must clearly outdo the one before it. It is always the same subject transforming itself, never another main subject; when the player describes several people, the subject is all of them: they are all seen in every picture, doing something together. Show it in a different pose, action or moment at every stage.\n" +
            "For each stage give \"name\": a French title (3 to 8 words); \"picture\": one concrete English sentence for an image generator " +
            "of at most 40 words " + (if (LadderCriteria.people(text).isEmpty()) "describing the subject at this stage (shape, size, materials, details)" else "saying what they do at this stage (pose, action, power)") + (if (placed) SPOT_SAID else " AND the place around it: a setting that fits this stage and " +
            "grows with it (from a modest place at stage 1 to a grandiose one at stage 15), with real background details.\n") +
            richnessPlan(placed) + (if (placed) SPOTS_PLAN else PLACES_PLAN) + criteriaPlan(criteria) +
            peoplePlan(LadderCriteria.people(text).size, placed, someone) + posturePlan(LadderCriteria.people(text).size, twist, false, someone) +
            "Every person is an adult, of the same age in every picture: growing means power, skill or wealth, never growing up; never call them young, small, short or a child, never compare their sizes.\n" +
            "Never reuse the " + (if (placed) "spot" else "place") + ", the action nor the main object of an earlier floor. Every \"name\" is in French, and no two floors have the same name.\n" +
            "Also give \"scene\": the look shared by every picture, in a few English words. When the player's description names an art style or a medium, it is that one. Otherwise it is exactly \"" + PLAIN_LOOK + "\". Never a background, a light nor a mood.\n" +
            NAME_RULE + stagesFormat(criteria, true, LadderCriteria.people(text).size, placed)
    }

    /** A story the player told for a run: where it happens and who, then its moments in order (English). */
    data class RunStory(val setting: String, val steps: List<String>)

    /** First question of a run's stages (as on the PC, StoryQuestion): is the description a story, maybe one per run? */
    fun storyQuestion(text: String): String =
        "The player of a game described, in French, the 15 pictures they want for the floors of a run: \"" + clean(LadderCriteria.split(text).first) + "\".\n" +
            "Decide whether this is a STORY: an ordered series of moments or changes (for example first this, then that, finally this). " +
            "It may hold several separate stories, one per run (a first one, a second one, a third one...).\n" +
            "For each story give \"setting\": one English sentence with the place and the subject (who or what, their look), and \"steps\": " +
            "its moments in the player's order, one short English sentence each, keeping every detail the player gave (clothes, expressions, actions), " +
            "never adding moments of your own and never merging two of them.\n" +
            "A description that is not a story (one subject that simply grows) gets an empty list.\n" +
            "Answer with JSON only, no other text: {\"stories\":[{\"setting\":\"...\",\"steps\":[\"...\",\"...\"]}]}"

    /** The story of run [run] (stories taken in turn); fewer than 2 steps or none gives empty steps. Null when unreadable. */
    fun parseStory(answer: String, run: Int): RunStory? {
        val root = json(answer) ?: return null
        val list = root.opt("stories") as? org.json.JSONArray ?: return null
        val stories = mutableListOf<RunStory>()
        for (i in 0 until list.length()) {
            val e = list.opt(i) as? JSONObject ?: continue
            val steps = e.opt("steps") as? org.json.JSONArray ?: continue
            val kept = (0 until steps.length()).mapNotNull { steps.opt(it) as? String }.map { short(clean(it), 300) }
                .filter { it.isNotEmpty() }.take(LadderMath.STAGES)
            if (kept.size >= 2) stories.add(RunStory(short(clean(text(e, "setting")), 300), kept))
        }
        return if (stories.isEmpty()) RunStory("", emptyList()) else stories[max(0, run) % stories.size]
    }

    /** How a story speeds up (as on the PC, StoryCurve): early steps get more floors, the last ones fewer. */
    const val STORY_CURVE = 1.6

    /** Where floor [stage] stands in [story], paced by [STORY_CURVE] (as on the PC, StoryBeat). */
    fun storyBeat(story: RunStory, stage: Int): String {
        val n = story.steps.size
        val p = Math.pow((stage - 1).toDouble() / (LadderMath.STAGES - 1), STORY_CURVE) * (n - 1)
        val k = floor(p + 1e-9).toInt()
        val f = p - k
        fun step(i: Int) = "step " + (i + 1) + " (" + story.steps[i].trimEnd('.') + ")"
        if (k >= n - 1 || f < 0.12) return "exactly " + step(min(k, n - 1))
        if (f < 0.4) return "just after " + step(k) + ", the first signs of " + step(k + 1)
        if (f < 0.65) return "halfway from " + step(k) + " to " + step(k + 1)
        return "almost at " + step(k + 1) + ", but not fully yet"
    }

    /** The stages of a story run, from the code's floor plan (as on the PC, StoryStagesQuestion); read by [parseRunStages]. */
    fun storyStagesQuestion(text: String, story: RunStory, twist: Int, someone: Boolean? = null): String {
        val (subject, criteria) = LadderCriteria.split(text)
        val place = LadderCriteria.placeOf(text)
        val placed = place.isNotEmpty()
        val plan = (1..LadderMath.STAGES).joinToString("\n") { s -> "Floor " + s + ": " + storyBeat(story, s) + "." }
        return "You design the 15 floors of one run of a game: one story told in 15 pictures, one per floor. The player described it (in French): \"" + clean(subject) + "\".\n" +
            (if (story.setting.isNotEmpty()) "Setting and subject: " + story.setting + "\n" else "") +
            placeRule(place) +
            "The story's steps, in order:\n" + story.steps.mapIndexed { i, s -> "" + (i + 1) + ". " + s }.joinToString("\n") + "\n" +
            "The steps are spread out over the whole run, slowly at first and faster near the end; the last step is for floor 15 alone. Follow this plan exactly, " +
            "floor by floor: every picture goes further than the one before, never jumping ahead of its floor's place in the plan and never going back. " +
            "Between two steps, show the gradual moments in between.\n" +
            plan + "\n" +
            "It is always the same subject (same person or thing, same look) in every picture, never another main subject; when the player describes several people, they are all seen in every picture, doing something together.\n" +
            "Two floors in a row must never look alike: at every floor change the pose and the action, the camera angle or distance, and the spot in the place " +
            (if (placed) "(never another place)" else "(or the place itself when the story allows it)") + ", even where the story only moves a little. Every floor gets its own name, never the name of another floor with a word changed.\n" +
            "A floor's name says the subject's role in its picture and the place, never where the floor sits in the plan: " +
            "no words like first, halfway, almost, just after, start, step, nor their French versions (premier, à moitié, presque, début, étape).\n" +
            "For each floor give \"name\": a French title (3 to 8 words); \"picture\": one concrete English sentence for an image generator " +
            "of at most 40 words " + (if (LadderCriteria.people(text).isEmpty()) "describing the subject at this moment (look, clothes, expression, pose, action)" else "saying what they do at this moment (pose, action)") + (if (placed) SPOT_SAID else " AND the place around it, with real background details.\n") +
            richnessPlan(placed) + criteriaPlan(criteria) +
            peoplePlan(LadderCriteria.people(text).size, placed, someone) + posturePlan(LadderCriteria.people(text).size, twist, true, someone) +
            "Every person is an adult, of the same age in every picture: growing means power, skill or wealth, never growing up; never call them young, small, short or a child, never compare their sizes.\n" +
            "Never reuse the " + (if (placed) "spot" else "place") + ", the action nor the main object of an earlier floor. Every \"name\" is in French, and no two floors have the same name.\n" +
            "Also give \"scene\": the look shared by every picture, in a few English words. When the player's description names an art style or a medium, it is that one. Otherwise it is exactly \"" + PLAIN_LOOK + "\". Never a background, a light nor a mood.\n" +
            NAME_RULE + stagesFormat(criteria, false, LadderCriteria.people(text).size, placed)
    }

    /** The enemies' bestiary: (French name, English look). Enemies never come from the player's subject (as on the PC). */
    val BESTIARY: Array<Pair<String, String>> = arrayOf(
        "Gobelin" to "a sly goblin with a crooked dagger",
        "Diablotin" to "a grinning little imp with bat wings",
        "Gelée" to "a wobbly slime blob with two angry eyes",
        "Squelette" to "a rattling skeleton warrior with a rusty sword",
        "Chauve-souris" to "a snarling bat",
        "Araignée" to "a hairy spider with glowing eyes",
        "Loup" to "a snarling grey wolf",
        "Golem" to "a stone golem with glowing runes",
        "Spectre" to "a floating ghost in tattered robes",
        "Champignon" to "a walking poisonous mushroom with fangs",
        "Rat géant" to "a rat with red eyes and sharp teeth",
        "Scorpion" to "a scorpion with a raised glowing stinger",
        "Corbeau" to "a black raven with sharp claws",
        "Gargouille" to "a stone gargoyle with spread wings",
        "Serpent" to "a coiled serpent with shining scales",
        "Épouvantail" to "a living scarecrow with a carved grin",
        "Armure hantée" to "an empty suit of armour moving on its own",
        "Kobold" to "a scaly kobold with a spear",
        "Feu follet" to "a mischievous will-o'-the-wisp of flame",
        "Crapaud" to "a fat warty toad with a long tongue",
        "Mimique" to "a treasure chest monster with teeth and a tongue",
        "Ours" to "an angry bear",
        "Harpie" to "a screeching harpy with feathered wings",
        "Troll" to "a brutish troll with a wooden club",
        "Sanglier" to "a charging wild boar with big tusks",
        "Mante" to "a praying mantis with blade arms",
        "Automate" to "a clockwork automaton soldier",
        "Élémentaire" to "a swirling elemental spirit",
        "Minotaure" to "a minotaur with a double axe",
        "Basilic" to "a basilisk lizard with a crest",
        "Wyverne" to "a wyvern with leathery wings",
        "Liche" to "a skeletal sorcerer with a glowing staff",
    )

    /** The two enemies of [floor] in run [run] as a stage row's Enemies JSON (as on the PC, RunEnemies). */
    fun runEnemies(twist: Int, run: Int, floor: Int): String {
        val words = TWISTS[twist.coerceIn(0, TWISTS.size - 1)].second
        val size = if (floor <= 5) "small" else if (floor <= 10) "fearsome" else "colossal legendary"
        val n = BESTIARY.size
        val a = ((run.toLong() * 7919 + floor.toLong() * 104729 + 13) % n).toInt()
        val b = (a + 1 + ((run.toLong() * 31 + floor * 17) % (n - 1)).toInt()) % n
        return "[" + listOf(BESTIARY[a], BESTIARY[b]).joinToString(",") { x ->
            "{\"name\":" + jsonString(x.first) + ",\"look\":" + jsonString("a " + size + " " + x.second.substring(x.second.indexOf(' ') + 1) + ", " + words) + "}"
        } + "]"
    }

    /** One stage of a run: name, picture (with its setting), enemies as JSON [{"name","look"}x2]. */
    data class RunStage(val name: String, val picture: String, val enemies: String)

    /** The 15 stages of a run (enemies from [runEnemies]); the shared scene goes into stage 1's picture. Null when
     *  unreadable or short, or when a criterion of the game's [subject] came without its states. */
    fun parseRunStages(answer: String, twist: Int, run: Int, subject: String = ""): List<RunStage>? {
        val root = json(answer) ?: return null
        val scene = short(text(root, "scene"), 300)
        val list = root.opt("stages") as? org.json.JSONArray ?: return null
        // The player's description of the subject, first in every picture (their own words when the translation is missing).
        val people = LadderCriteria.people(subject)
        val same = same(people)
        val known = if (people.size == 1) english(LadderCriteria.characterOf(people[0])) else ""
        // The place as the AI said it once in English, or in the player's own words.
        val chosen = LadderCriteria.placeOf(subject)
        // The mood is the code's too: told to the AI, « winter » froze the place itself.
        val place = if (chosen.isEmpty()) "" else short(clean(text(root, "place")), 300).ifEmpty { clean(chosen) }.trimEnd('.') + ", " + MOODS[twist.coerceIn(0, MOODS.size - 1)]
        // What never changes, as withFixedSaid left it in the subject.
        val kept = clean(LadderCriteria.fixedOf(subject))
        val criteria = LadderCriteria.split(subject).second.size
        var evolution = evolution(root).take(criteria)
        if (evolution.size < criteria) return null
        // Several criteria: the sentences that show them all at once, never one after the other.
        if (criteria > 1) evolution = listOf((root.opt("together") as? JSONObject)?.let { states(it, 400) } ?: return null)
        val stages = mutableListOf<RunStage>()
        for (i in 0 until list.length()) {
            val e = list.opt(i) as? JSONObject ?: continue
            val name = text(e, "name")
            var picture = text(e, "picture")
            if (name.isEmpty() || picture.isEmpty()) continue
            picture = short(picture, 500)
            // The criteria's states at this floor, said by the code: never ahead, never forgotten.
            for (states in evolution) picture = picture.trimEnd('.') + ". " + states[criteriaState(stages.size + 1)]
            // Left as « this person », a known character was drawn as anybody: said by name instead.
            if (known.isNotEmpty()) picture = picture.replace(they(1), known, ignoreCase = true)
            if (kept.isNotEmpty()) picture = picture.trimEnd('.') + FIXED_SAID + kept.trimEnd('.')
            if (place.isNotEmpty()) picture = picture.trimEnd('.') + PLACE_SAID + place.trimEnd('.')
            if (same.isNotEmpty()) picture = same + SCENE_MARK + picture
            stages.add(RunStage(short(stageName(name, subject), 60), picture, runEnemies(twist, run, stages.size + 1)))
            if (stages.size == LadderMath.STAGES) break
        }
        if (stages.size < LadderMath.STAGES) return null
        if (scene.isNotEmpty()) for (i in stages.indices) stages[i] = stages[i].copy(picture = stages[i].picture.trimEnd('.') + LOOK_MARK + scene)
        return stages
    }

    private const val SEVERAL = "Exactly " // how the pictures of several people start
    private const val ONE = "One grown adult, " // and of one
    private const val PLACE_SAID = ". Place: " // before the place the player chose
    private const val FIXED_SAID = ". Exact details: " // before what never changes
    private const val SCENE_MARK = ". Scene: " // between the people and what happens
    private const val LOOK_MARK = ". Look: " // before the look shared by every picture

    const val LOT_TITLES_LENGTH = 400

    /** « La vente aux enchères »: a title for each lot, in the order of the sale, that hints at what its picture shows (as on the PC, LotTitlesQuestion). */
    fun lotTitlesQuestion(text: String, pictures: List<String>): String =
        "Six tableaux sont cachés sous un voile. Leur sujet principal est toujours le même (décrit par le joueur) : « " + clean((listOf(LadderCriteria.split(text).first) + LadderCriteria.people(text)).joinToString(", ")) + " ».\n" +
            "Pour chacun, écris un titre français de 3 à 7 mots qui parle de CE sujet principal : ce qu'il fait, ce qu'il porte, son expression ou son allure dans cette image. Jamais un titre sur un animal, un objet, une autre personne ou le décor : ils peuvent seulement accompagner le sujet.\n" +
            "Le titre donne très envie de soulever le voile : il montre un détail vrai de l'image et tait le reste. Ton joueur, un peu insolent, jamais de blague absurde. Les images sont décrites en anglais : traduis tout, aucun mot anglais dans un titre. Jamais un nom propre, jamais dire si l'image est simple ou grandiose.\n" +
            "Exemples pour « une chevalière » : « Elle a gardé l'armure, pas le casque » ; « Une chevalière qui ne baisse pas les yeux » ; « Trempée, mais toujours debout »\n" +
            "Les images :\n" +
            pictures.mapIndexed { i, p -> "${i + 1}. " + sceneOf(p) }.joinToString("\n") +
            "\nLes six titres sont tous différents et ne commencent pas tous pareil. Réponds seulement avec le JSON, dans le même ordre : {\"titles\":[\"…\",\"…\",\"…\",\"…\",\"…\",\"…\"]}"

    /** The titles of an [answer] to [lotTitlesQuestion], null unless there is one for each lot. */
    fun parseLotTitles(answer: String, lots: Int): List<String>? {
        val list = json(answer)?.opt("titles") as? org.json.JSONArray ?: return null
        val titles = (0 until list.length()).map { i -> short(clean(list.opt(i) as? String ?: "").trim('«', '»', ' ', '\u00A0', '.', '['), 80) }
        return titles.takeIf { it.size == lots && it.all { t -> t.isNotEmpty() } }
    }

    /** The stages of a sale with its lots' titles, kept in enemies (a sale has no enemies). */
    fun withLotTitles(stages: List<RunStage>, lots: List<Int>, titles: List<String>): List<RunStage> =
        stages.mapIndexed { i, s -> lots.indexOf(i + 1).let { if (it >= 0) s.copy(enemies = titles[it]) else s } }

    /** The title kept in a stage's Enemies; "" when it holds enemies (a sale written before the titles). */
    fun lotTitle(enemies: String): String = if (enemies.startsWith('[')) "" else enemies

    /** What happens in a picture's sentence: without who is in it nor the look they all share. */
    private fun sceneOf(picture: String): String {
        val scene = picture.substringAfter(SCENE_MARK)
        val look = scene.lastIndexOf(LOOK_MARK)
        val seen = if (look > 0) scene.substring(0, look) else scene
        val place = seen.lastIndexOf(PLACE_SAID)
        val bare = if (place > 0) seen.substring(0, place) else seen
        val kept = bare.lastIndexOf(FIXED_SAID)
        return clean(if (kept > 0) bare.substring(0, kept) else bare)
    }

    const val NAMES_LENGTH = 200

    /** Asked first when the player describes nobody: who their sentence calls by name (as on the PC, NamesQuestion). */
    fun namesQuestion(text: String): String =
        "Trouve les noms propres de personnages ou de personnes dans cette phrase : « " + clean(LadderCriteria.split(text).first) + " ».\n" +
            "Exemples : « Lara Croft qui explore » → {\"names\":[\"Lara Croft from Tomb Raider\"]} ; « une sorcière dans la forêt » → {\"names\":[]} ; " +
            "« geralt et ciri au marché » → {\"names\":[\"Geralt from The Witcher\",\"Ciri from The Witcher\"]} ; « un château de sable » → {\"names\":[]} ; " +
            "« Zelda et un chevalier blond » → {\"names\":[\"Zelda from The Legend of Zelda\",\"un chevalier blond\"]} ; « une fée et un chevalier » → {\"names\":[]}\n" +
            "Réponds seulement avec le JSON."

    /** The game's Subject for the stages question and its answer: when nobody is described but the sentence names someone, they
     *  are added as its people, from the [answer] to [namesQuestion] (as on the PC, WithNamed). */
    fun withNamed(text: String, answer: String): String {
        if (LadderCriteria.people(text).isNotEmpty()) return text
        val root = json(answer) ?: return text
        val (subject, criteria) = LadderCriteria.split(text)
        val who = who(root, subject)
        return if (who.isEmpty()) text else LadderCriteria.withSame(LadderCriteria.join(subject, criteria, who), text)
    }

    const val SOMEONE_LENGTH = 60

    /** Asked when nobody is described nor named: is there anybody in the player's sentence (as on the PC, SomeoneQuestion)? */
    fun someoneQuestion(text: String): String =
        "Y a-t-il des personnes dans ce que décrit cette phrase : « " + clean(LadderCriteria.split(text).first) + " » ? Une personne, un métier, un groupe de gens ou un personnage au corps humain comptent. Une chose, une plante, un animal, un monstre ou un lieu ne comptent pas.\n" +
            "Exemples : « une sorcière dans la forêt » → {\"someone\":true} ; « un château de sable » → {\"someone\":false} ; « des musiciens de rue » → {\"someone\":true} ; « un chat sur un toit » → {\"someone\":false} ; " +
            "« deux rivales » → {\"someone\":true} ; « une fusée » → {\"someone\":false}\n" +
            "Réponds seulement avec le JSON."

    /** The small question to ask before the stages (as the PC's WriteStagesAsync): who is named, else whether there is anybody, then what never
     *  changes; (its name, the question, the answer's length), null when all are in [asked]. */
    fun firstQuestion(text: String, asked: List<String>): Triple<String, String, Int>? {
        val nobody = LadderCriteria.people(text).isEmpty()
        return when {
            nobody && "names" !in asked -> Triple("names", namesQuestion(text), NAMES_LENGTH)
            nobody && "someone" !in asked -> Triple("someone", someoneQuestion(text), SOMEONE_LENGTH)
            LadderCriteria.fixedOf(text).isNotEmpty() && "fixed" !in asked -> Triple("fixed", fixedQuestion(text), FIXED_LENGTH)
            else -> null
        }
    }

    /** Whether the player's sentence has a person in it, from the [answer] to [someoneQuestion]; null when it does not say (as on the PC, HasSomeone). */
    fun hasSomeone(answer: String): Boolean? = json(answer)?.opt("someone") as? Boolean

    /** A name that is not in the sentence is left out. */
    private fun who(root: JSONObject, subject: String): List<String> {
        val who = root.opt("names") as? org.json.JSONArray ?: return emptyList()
        return (0 until who.length()).mapNotNull { who.opt(it) as? String }.map { short(clean(it), 120) }
            .filter { n -> n.split(' ', ',', '(', ')', '\'', '’').firstOrNull { it.length > 2 }?.let { subject.contains(it, ignoreCase = true) } ?: false }
            .map { if (" from " in it) LadderCriteria.personOf(emptyList(), "", it) else it }.take(LadderCriteria.MAX_PEOPLE)
    }

    private val FROM = Regex("^(.+?) (?:de la |de l['’]|du |des |de |d['’])(.+)$")

    /** « Tracer d'Overwatch » → « Tracer from Overwatch » (as on the PC, English). */
    private fun english(character: String): String = FROM.find(character)?.let { it.groupValues[1] + " from " + it.groupValues[2] } ?: character

    /** A known character is said by name, as the player wrote it too (« Jeanne d'Arc »), then the player's other words about them. */
    private fun said(person: String): String {
        val name = LadderCriteria.characterOf(person)
        return if (name.isEmpty()) person else english(name) + (if (english(name) == name) "" else " ($name)") + ", an adult, instantly recognizable, with the true gender, face and hair of this character" + (if (',' in person) person.substring(person.indexOf(',')) else "")
    }

    /** The people as said in every picture, in the player's words (as on the PC, Same); several each keep their side. */
    private fun same(people: List<String>): String {
        if (people.isEmpty()) return ""
        val all = people.map { short(clean(said(it)), 400).trimEnd('.') }
        return if (all.size == 1) (if (LadderCriteria.characterOf(people[0]).isEmpty()) ONE + all[0] else all[0]) else SEVERAL + (if (all.size == 2) "two" else "three") + " grown adults of about the same height, all clearly seen, their looks never mixed. On the left, " + all[0] +
            (if (all.size == 3) ". In the middle, " + all[1] else "") + ". On the right, " + all.last()
    }

    /** The answer's "evolution": one object of states per criterion; one without all its states is left out. */
    private fun evolution(root: JSONObject): List<List<String>> {
        val all = root.opt("evolution") as? org.json.JSONArray ?: return emptyList()
        return (0 until all.length()).mapNotNull { all.opt(it) as? JSONObject }
            .mapNotNull { states(it, 200) }
    }

    /** The six states of one object of the answer, or null when one is missing. */
    private fun states(one: JSONObject, length: Int): List<String>? =
        CRITERIA_STATES.map { short(clean(text(one, it)), length) }.takeIf { states -> states.all { it.isNotEmpty() } }

    /** The enemies (name, look) of a stage row's Enemies JSON (two at least; placeholders when unreadable). */
    fun enemies(json: String): List<Pair<String, String>> {
        val list = mutableListOf<Pair<String, String>>()
        try {
            val a = org.json.JSONArray(if (json.isBlank()) "[]" else json)
            for (i in 0 until a.length()) { val e = a.opt(i) as? JSONObject ?: continue; list.add(text(e, "name") to text(e, "look")) }
        } catch (e: org.json.JSONException) {
        }
        while (list.size < 2) list.add("Ennemi" to "a small menacing creature")
        return list
    }

    /** LadderShot.Stage of enemy [e] (0, 1) of [floor]: kept apart from the stage pictures (1..15). */
    fun enemyStage(floor: Int, e: Int): Int = 100 + floor * 2 + e
    fun isEnemyStage(stage: Int): Boolean = stage > 100

    fun enemyPrompt(look: String): String =
        "An enemy for a game: " + look.trimEnd('.') + ". One single figure, centered, full body, facing the viewer, " +
            "on a simple softly blurred background, detailed digital illustration, no text, no letters."

    /** Where the camera is for the pictures of the ranks D, C and B, told first to the image generator (as on the PC, Framings). */
    val FRAMINGS: Array<String> = arrayOf(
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
    )

    /** And for the ranks A and S: the whole scene is always in the frame (as on the PC, WideFramings). */
    val WIDE_FRAMINGS: Array<String> = arrayOf(
        "wide view from far across the place, everything around visible",
        "wide view from high up, looking down over the whole place",
        "wide view from the ground, large things close to the lens in front",
        "wide view from the side, the subject on the left and the place opening far behind on the right",
        "wide view from a corner, the lines of the place running away diagonally",
        "wide tilted view caught in the middle of a movement",
        "wide view through things close to the lens, the subject on the right in the middle distance",
    )

    // The framings that would hide a face, said for someone, then for several people.
    private const val CLOSE = 2
    private const val BEHIND = 4
    private const val CUT = 10

    /** The camera of a stage, never twice in a run (as on the PC, FramingOf). */
    fun framingOf(run: Int, stage: Int): String =
        if (rankOf(stage) < 3) FRAMINGS[nearFraming(run, stage)] else WIDE_FRAMINGS[((run.toLong() * 3 + stage.toLong() * 2) % WIDE_FRAMINGS.size).toInt()]

    private fun nearFraming(run: Int, stage: Int): Int = ((run.toLong() * 5 + stage.toLong() * 4) % FRAMINGS.size).toInt()

    /** The same with every face in it: somebody described by the player, or several people (as on the PC, FramingFor). */
    private fun framingFor(picture: String, run: Int, stage: Int): String {
        val several = picture.startsWith(SEVERAL)
        if (!several && SCENE_MARK !in picture) return framingOf(run, stage)
        val near = if (rankOf(stage) < 3) nearFraming(run, stage) else -1
        if (several) return when (near) {
            CLOSE -> "close on the group, everyone in the frame"
            BEHIND -> "the group seen from the side, turned toward each other"
            CUT -> "the group low in the frame, seen at an angle from the right"
            else -> framingOf(run, stage)
        } + ", every face visible"
        return when (near) {
            CLOSE -> "very close, the face and the shoulders filling the frame, off-centre"
            BEHIND -> "seen from three quarters behind, the face turned back and visible"
            else -> framingOf(run, stage) + ", the face visible"
        }
    }

    /** The look the AI gives when the player names no style. */
    const val PLAIN_LOOK = "realistic photograph, true-to-life skin and materials"

    // What the image generator is told instead (as on the PC): with « realistic photograph » and the ranks' words, every picture looked made in a studio.
    private const val SNAPSHOT_FIRST = "Ordinary unposed phone photo, "
    private const val SNAPSHOT_LOOK = "an everyday snapshot taken in a hurry with a phone, only the light that is really there, off-centre and a little crooked, uneven exposure, slight grain and softness, " +
        "real skin with pores and small flaws, creased, worn and used materials, dull natural colours, unretouched"

    /** What each rank (D to S) becomes in an everyday photo: richer, never more polished (as on the PC, SnapshotWords). */
    val SNAPSHOT_WORDS: Array<String> = arrayOf(
        "very plain, almost nothing around",
        "a few ordinary things around",
        "a lived-in background, the mood of that hour of the day",
        "a busy real scene, things lying in front and behind, something caught as it happens",
        "a huge real place full of things to notice near and far, impressive and yet simply seen by someone who was there",
    )

    /** A stage picture's prompt: generated fresh each time, this stage's camera first (as on the PC, RunPicturePrompt). [styled]: the
     *  player calls one of their own styles, which then decides the look. */
    fun runPicturePrompt(picture: String, run: Int, stage: Int, styled: Boolean = false): String {
        val framing = framingFor(picture, run, stage)
        var said = picture.trimEnd('.')
        val everyday = !styled && said.endsWith(LOOK_MARK + PLAIN_LOOK, ignoreCase = true)
        if (everyday) said = said.dropLast(PLAIN_LOOK.length) + SNAPSHOT_LOOK
        return (if (everyday) SNAPSHOT_FIRST + framing else framing.substring(0, 1).uppercase(java.util.Locale.ROOT) + framing.substring(1)) + ". " + said + ". " +
            (if (everyday) SNAPSHOT_WORDS[rankOf(stage)] else RANKS[rankOf(stage)].words) + ", no text, no letters."
    }

    fun runEditPrompt(nextPicture: String): String =
        "Transform the subject and its surroundings into this: " + nextPicture.trimEnd('.') + ". It is the same subject, grown into its next stage, " +
            "and the setting changes to fit it. Keep exactly the same art style and lighting. Do not add any other main subject."

    fun weakSpotQuestion(hint: String?): String =
        "This picture is an enemy in a clicker game. Find 2 to 4 weak points of the main subject, where the player clicks for a critical hit: " +
            "small, distinct parts of the subject itself, never the background. " +
            (if (hint.isNullOrBlank()) "" else "The player chose what the weak points are (in French): \"" + clean(hint) + "\". Find exactly those. ") +
            "Answer with JSON only: [{\"label\":\"short English name\",\"bbox_2d\":[x1,y1,x2,y2]}], coordinates from 0 to 1000 relative to the picture's width and height."

    /** A box (or zone) in 0..1000 of the picture's width and height. */
    data class Box(val x1: Double, val y1: Double, val x2: Double, val y2: Double)

    /** The boxes (0..1000) of a weak points answer, whatever text is around its JSON array. */
    fun parseBoxes(input: String): List<Box> {
        val list = mutableListOf<Box>()
        if (input.isBlank()) return list
        var answer = input
        val think = answer.lastIndexOf("</think>")
        if (think >= 0) answer = answer.substring(think + 8)
        val start = answer.indexOf('[')
        val end = answer.lastIndexOf(']')
        if (start < 0 || end <= start) return list
        try {
            val a = org.json.JSONArray(answer.substring(start, end + 1))
            for (i in 0 until a.length()) {
                val e = a.opt(i) as? JSONObject ?: continue
                val b = e.opt("bbox_2d") as? org.json.JSONArray ?: continue
                if (b.length() != 4) continue
                val v = DoubleArray(4) { (b.opt(it) as? Number)?.toDouble() ?: Double.NaN }
                if (v.any { it.isNaN() }) continue
                list.add(Box(minOf(v[0], v[2]), minOf(v[1], v[3]), maxOf(v[0], v[2]), maxOf(v[1], v[3])))
            }
        } catch (e: org.json.JSONException) {
        }
        return list
    }

    const val ZONE_MAX_SIDE = 200.0
    const val ZONE_MIN_SIDE = 70.0
    const val ZONES_MAX = 4

    /**
     * The pink zones kept from the boxes ([first] = asked with the player's hint, then [more] = the AI's own pick, used
     * only while fewer than 2): clamped, big ones shrunk to ZONE_MAX_SIDE around their centre, tiny ones grown to
     * ZONE_MIN_SIDE, repeats dropped, 4 at most; none at all = the middle of the picture. JSON for LadderShot.Zones.
     */
    fun cleanZones(first: List<Box>, more: List<Box>? = null): String {
        val kept = mutableListOf<Box>()
        fun take(boxes: List<Box>, onlyToTwo: Boolean) {
            for (b in boxes) {
                if (kept.size >= ZONES_MAX || (onlyToTwo && kept.size >= 2)) return
                var cx = (b.x1 + b.x2) / 2
                var cy = (b.y1 + b.y2) / 2
                val w = (b.x2 - b.x1).coerceIn(ZONE_MIN_SIDE, ZONE_MAX_SIDE)
                val h = (b.y2 - b.y1).coerceIn(ZONE_MIN_SIDE, ZONE_MAX_SIDE)
                cx = cx.coerceIn(w / 2, 1000 - w / 2)
                cy = cy.coerceIn(h / 2, 1000 - h / 2)
                val z = Box(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2)
                if (kept.any { k -> abs((k.x1 + k.x2) / 2 - cx) < 40 && abs((k.y1 + k.y2) / 2 - cy) < 40 }) continue
                kept.add(z)
            }
        }
        take(first, false)
        if (more != null) take(more, true)
        if (kept.isEmpty()) kept.add(Box(400.0, 400.0, 600.0, 600.0))
        return "[" + kept.joinToString(",") { k ->
            "[" + listOf(k.x1, k.y1, k.x2, k.y2).joinToString(",") { LadderNumbers.roundTrip(Math.rint(it)) } + "]"
        } + "]"
    }

    /** Side (0..1000) of a weak point the player places by tapping. */
    const val ZONE_TAP_SIDE = 140.0

    /** A tap inside a zone removes it, elsewhere adds one centred on it while fewer than [ZONES_MAX] (as on the PC, ToggleZone). */
    fun toggleZone(zones: List<Box>, x: Double, y: Double): List<Box> {
        val list = zones.toMutableList()
        val hit = list.indexOfFirst { x >= it.x1 - 10 && x <= it.x2 + 10 && y >= it.y1 - 10 && y <= it.y2 + 10 }
        if (hit >= 0) { list.removeAt(hit); return list }
        if (list.size >= ZONES_MAX) return list
        val h = ZONE_TAP_SIDE / 2
        val cx = x.coerceIn(h, 1000 - h)
        val cy = y.coerceIn(h, 1000 - h)
        list.add(Box(cx - h, cy - h, cx + h, cy + h))
        return list
    }

    /** The zones of a LadderShot.Zones value (0..1000); empty when none or unreadable. */
    fun zones(json: String): List<Box> {
        val list = mutableListOf<Box>()
        try {
            val a = org.json.JSONArray(if (json.isBlank()) "[]" else json)
            for (i in 0 until a.length()) {
                val z = a.opt(i) as? org.json.JSONArray ?: continue
                if (z.length() != 4) continue
                val v = DoubleArray(4) { (z.opt(it) as? Number)?.toDouble() ?: 0.0 }
                list.add(Box(v[0], v[1], v[2], v[3]))
            }
        } catch (e: org.json.JSONException) {
        }
        return list
    }

    /** A string as the PC's System.Text.Json writes it (default encoder: everything outside printable ASCII and the
     *  HTML-sensitive characters as \uXXXX), so both devices write the same text. */
    fun jsonString(s: String): String {
        val b = StringBuilder(s.length + 2).append('"')
        for (c in s) {
            when (c) {
                '\b' -> b.append("\\b")
                '\t' -> b.append("\\t")
                '\n' -> b.append("\\n")
                '\u000C' -> b.append("\\f")
                '\r' -> b.append("\\r")
                '\\' -> b.append("\\\\")
                else -> if (c.code in 0x20..0x7E && c !in "\"&'+<>`") b.append(c)
                else b.append("\\u").append(String.format(java.util.Locale.ROOT, "%04X", c.code))
            }
        }
        return b.append('"').toString()
    }

    // The JSON object in an answer: fences and any text around it ignored; null when none parses.
    private fun json(input: String): JSONObject? {
        if (input.isBlank()) return null
        var answer = input
        val think = answer.lastIndexOf("</think>")
        if (think >= 0) answer = answer.substring(think + 8)
        val start = answer.indexOf('{')
        val end = answer.lastIndexOf('}')
        if (start < 0 || end <= start) return null
        return try {
            JSONObject(answer.substring(start, end + 1))
        } catch (e: org.json.JSONException) {
            null
        }
    }

    private fun text(e: JSONObject, key: String): String = (e.opt(key) as? String)?.trim() ?: ""

    private fun short(s: String, max: Int): String = if (s.length <= max) s else s.substring(0, max).trimEnd()

    private fun clean(s: String): String = s.replace('"', '\'').replace('\n', ' ').trim()
}
