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
    /// <summary>The model's text for `kind` (ScreenshotReading.Recipe / Words) from encoded pictures (PNG, JPEG…).</summary>
    public static async Task<string> ReadAsync(string kind, IReadOnlyList<byte[]> pictures)
    {
        if (!ScreenshotReading.IsKind(kind)) throw new InvalidOperationException("Lecture inconnue.");
        if (pictures.Count == 0) throw new InvalidOperationException("Aucune capture.");
        if (pictures.Count > ScreenshotReading.MaxPictures)
            throw new InvalidOperationException($"{ScreenshotReading.MaxPictures} captures au plus.");
        var pngs = await Task.Run(() => pictures.Select(Prepare).ToList());
        var answer = await ComfyUi.Instance.SeeAllAsync(pngs, ScreenshotReading.Question(kind), ScreenshotReading.AnswerLength);
        return kind == ScreenshotReading.Words ? ScreenshotReading.WordLines(answer) : ScreenshotReading.Clean(answer);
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
