package com.akashicrecords.ladder

import org.json.JSONObject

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
