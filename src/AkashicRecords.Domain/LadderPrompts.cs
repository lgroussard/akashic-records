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
