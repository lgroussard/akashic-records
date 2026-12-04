using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace AkashicRecords.App;

// Headless check of the weak points (crit zones) of the planned roguelike: `--weakspots-check <outDir>` makes a few
// neutral test pictures with a setting, asks Qwen3-VL where their weak points are (on its own, then with a hint
// like a player's « Points faibles »), draws the boxes in pink and writes the raw answers and timings (report.txt).
// Nothing of the profile is used; like the other checks it runs beside the normal app.
public partial class App
{
    private static readonly (string Prompt, string Hint)[] WeakSpotPictures =
    [
        ("A two-tier vanilla cake with a red cherry on top, on a marble counter in a cozy bakery kitchen with copper pans hanging on the wall, warm light, detailed digital illustration.",
         "la cerise et la jonction entre les étages"),
        ("A cast-iron frying pan with a long wooden handle and a metal whisk resting in it, on an old stove in a rustic kitchen, detailed digital illustration.",
         "les poignées des ustensiles"),
        ("A giant five-tier wedding cake in a grand competition hall with spotlights and a crowd in the background, detailed digital illustration.",
         "les décorations du gâteau"),
        ("A wooden rolling pin and a copper saucepan with a long handle on a flour-dusted wooden table in a bakery, morning light, detailed digital illustration.",
         "les poignées des ustensiles"),
    ];

    internal static string WeakSpotQuestion(string? hint) =>
        "This picture is a boss in a clicker game. Find 2 to 4 weak points of the main subject, where the player clicks for a critical hit: "
        + "small, distinct parts of the subject itself, never the background. "
        + (string.IsNullOrWhiteSpace(hint) ? "" : "The player chose what the weak points are (in French): \"" + hint.Replace('"', '\'') + "\". Find exactly those. ")
        + "Answer with JSON only: [{\"label\":\"short English name\",\"bbox_2d\":[x1,y1,x2,y2]}], coordinates from 0 to 1000 relative to the picture's width and height.";

    private async void RunWeakSpotCheck(string outDir)
    {
        var report = new StringBuilder();
        var exit = 1;
        try
        {
            Directory.CreateDirectory(outDir);
            Sync.ComfyUi.ShareRunningForCheck = true;
            var comfy = Sync.ComfyUi.Instance;
            for (var i = 0; i < WeakSpotPictures.Length; i++)
            {
                var (prompt, hint) = WeakSpotPictures[i];
                var watch = Stopwatch.StartNew();
                var png = (await comfy.GenerateAsync(prompt, 1024, 1024, 1))[0];
                report.AppendLine($"picture {i + 1}: made in {watch.Elapsed.TotalSeconds:0} s — {prompt}");
                File.WriteAllBytes(Path.Combine(outDir, $"pic{i + 1}.png"), png);
                foreach (var (kind, h) in new[] { ("auto", (string?)null), ("hint", hint) })
                {
                    watch.Restart();
                    var answer = await comfy.SeeAsync(png, WeakSpotQuestion(h), 400);
                    var boxes = ParseBoxes(answer);
                    report.AppendLine($"  {kind}{(h is null ? "" : " « " + h + " »")}: {watch.Elapsed.TotalSeconds:0} s, {boxes.Count} boxes");
                    report.AppendLine("    raw: " + answer.Replace("\n", " "));
                    File.WriteAllBytes(Path.Combine(outDir, $"pic{i + 1}-{kind}.png"), DrawBoxes(png, boxes));
                }
            }
            exit = 0;
        }
        catch (Exception ex) { report.AppendLine("FAILED: " + ex); }
        finally
        {
            try { File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString()); } catch (IOException) { }
            Shutdown(exit);
        }
    }

    // The boxes of an answer (0..1000 coordinates), whatever text is around the JSON array.
    internal static List<(string Label, double X1, double Y1, double X2, double Y2)> ParseBoxes(string answer)
    {
        var list = new List<(string, double, double, double, double)>();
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
                var label = e.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? "" : "";
                list.Add((label, v[0], v[1], v[2], v[3]));
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static byte[] DrawBoxes(byte[] png, List<(string Label, double X1, double Y1, double X2, double Y2)> boxes)
    {
        using var bitmap = SKBitmap.Decode(png);
        using var canvas = new SKCanvas(bitmap);
        var pink = new SKColor(0xFF, 0x3D, 0x9A);
        using var fill = new SKPaint { Color = pink.WithAlpha(70), IsAntialias = true };
        using var line = new SKPaint { Color = pink, IsStroke = true, StrokeWidth = 6, IsAntialias = true };
        using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 28);
        using var text = new SKPaint { Color = SKColors.White, IsAntialias = true };
        foreach (var (label, x1, y1, x2, y2) in boxes)
        {
            var r = new SKRect((float)(x1 / 1000 * bitmap.Width), (float)(y1 / 1000 * bitmap.Height), (float)(x2 / 1000 * bitmap.Width), (float)(y2 / 1000 * bitmap.Height));
            canvas.DrawOval(r, fill);
            canvas.DrawOval(r, line);
            var w = font.MeasureText(label);
            var tag = new SKRect(r.MidX - w / 2 - 10, r.Top - 40, r.MidX + w / 2 + 10, r.Top - 4);
            canvas.DrawRoundRect(tag, 12, 12, new SKPaint { Color = pink, IsAntialias = true });
            canvas.DrawText(label, r.MidX - w / 2, r.Top - 12, font, text);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
