using AkashicRecords.Domain;
using SkiaSharp;

namespace AkashicRecords.App.Sync;

/// <summary>
/// « Lire des captures » on this PC (ScreenshotReading): the screenshots reduced to ScreenshotReading.MaxPixels, read
/// together by Qwen3-VL through ComfyUI (ComfyUi.SeeAllAsync), the answer cleaned. Used by the recipe page and by the
/// phone's « read » jobs (BlindCompute).
/// </summary>
public static class ScreenshotReader
{
    /// <summary>What was read, and for a recipe the photograph of the dish cut out of its screenshot (JPEG), if one shows it.</summary>
    public sealed record Reading(string Text, byte[]? Photo);

    /// <summary>The model's text for `kind` (ScreenshotReading.Recipe / Words) from encoded pictures (PNG, JPEG…).</summary>
    public static async Task<Reading> ReadAsync(string kind, IReadOnlyList<byte[]> pictures)
    {
        if (!ScreenshotReading.IsKind(kind)) throw new InvalidOperationException("Lecture inconnue.");
        if (pictures.Count == 0) throw new InvalidOperationException("Aucune capture.");
        if (pictures.Count > ScreenshotReading.MaxPictures)
            throw new InvalidOperationException($"{ScreenshotReading.MaxPictures} captures au plus.");
        var pngs = await Task.Run(() => pictures.Select(Prepare).ToList());
        var answer = await ComfyUi.Instance.SeeAllAsync(pngs, ScreenshotReading.Question(kind), ScreenshotReading.AnswerLength);
        if (kind == ScreenshotReading.Words) return new Reading(ScreenshotReading.WordLines(answer), null);
        var (text, box) = ScreenshotReading.TakePhoto(ScreenshotReading.Clean(answer), pictures.Count);
        return new Reading(text, box is null ? null : await Task.Run(() => Cut(pictures[box.Picture], box)));
    }

    // The box cut out of the screenshot as it was given (not the reduced one); null when it is too small for a cover.
    private static byte[]? Cut(byte[] encoded, ScreenshotReading.PhotoBox box)
    {
        using var source = SKBitmap.Decode(encoded);
        if (source is null) return null;
        var area = new SKRectI((int)(box.Left * source.Width), (int)(box.Top * source.Height),
            (int)(box.Right * source.Width), (int)(box.Bottom * source.Height));
        if (area.Width < 160 || area.Height < 120) return null;
        using var part = new SKBitmap();
        if (!source.ExtractSubset(part, area)) return null;
        using var image = SKImage.FromBitmap(part);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data?.ToArray();
    }

    /// <summary>A picture as PNG, no more than ScreenshotReading.MaxPixels.</summary>
    internal static byte[] Prepare(byte[] encoded)
    {
        using var source = SKBitmap.Decode(encoded) ?? throw new InvalidOperationException("Une des captures est illisible.");
        var pixels = (double)source.Width * source.Height;
        SKBitmap? scaled = null;
        try
        {
            var bitmap = source;
            if (pixels > ScreenshotReading.MaxPixels)
            {
                var f = Math.Sqrt(ScreenshotReading.MaxPixels / pixels);
                var info = new SKImageInfo(Math.Max(1, (int)(source.Width * f)), Math.Max(1, (int)(source.Height * f)));
                scaled = source.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell))
                         ?? throw new InvalidOperationException("Une des captures n'a pas pu être réduite.");
                bitmap = scaled;
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("Encodage PNG impossible.");
            return data.ToArray();
        }
        finally { scaled?.Dispose(); }
    }
}
