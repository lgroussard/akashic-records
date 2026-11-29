using SkiaSharp;

namespace AkashicRecords.App.Sync;

/// <summary>
/// What is done to an AI edit before it is kept: the AI redraws the whole picture, and every pass shifts its colours
/// a little and blurs or bends what it was not asked to touch, so edits of edits drift. This step compares the result
/// with the picture it was made from:
/// <list type="bullet">
/// <item>the colour shift the AI gave the parts that did not change (warmer, darker, more saturated…) is measured as
/// one colour transform, fitted on those parts only, and removed from the whole result, new objects included — they
/// keep their own colours and the AI's lighting, without the cast;</item>
/// <item>where the result matches the picture once that cast is removed, the picture's own pixels are put back, at the
/// picture's own size, with a soft edge around what changed (new objects, a moved arm, what the moved arm uncovered).</item>
/// </list>
/// Nothing is done when most of the picture changed (a new background, « make it night »): there is nothing left to
/// measure against, and a strong whole-picture change is taken as wanted. Nor when the user asked to keep the AI's colours.
/// </summary>
public static class EditColorFix
{
    /// <summary>What the step did, for the logs and the tests.</summary>
    public sealed record Report(bool Applied, double Unchanged, double Shift, string Why);

    /// <summary>Side of the small copies the measure is made on (the AI's small misplacements vanish at this size).</summary>
    private const int Measure = 192;

    /// <summary>Difference (0-255, colour distance) above which a spot of the small copies counts as changed. Lower keeps
    /// subtler wanted changes (shinier skin) at the price of a little more of the AI's background noise (tried 12/16/20).</summary>
    private const double Changed = 14;

    /// <summary>Below this share of unchanged spots there is nothing reliable to measure against.</summary>
    private const double MinUnchanged = 0.30;

    /// <summary>A transform moving colours more than this on average (0-255) is a wanted change, not drift.</summary>
    private const double MaxShift = 28;

    /// <summary>
    /// The result corrected (at the picture's size, opaque), or null when nothing was done (see the report).
    /// `zone`: white where the user painted the change (any size), always counted as changed.
    /// `restorePixels` false: only the colour cast is removed (at the result's size), nothing of the picture is put back.
    /// </summary>
    public static (SKBitmap? Picture, Report Report) Apply(SKBitmap before, SKBitmap after, SKBitmap? zone, bool restorePixels = true)
    {
        int w = before.Width, h = before.Height;
        // Without putting pixels back (a reference smaller than the result: its pixels would blur it), the result keeps its size.
        if (!restorePixels) (w, h) = (after.Width, after.Height);
        double ra = (double)w / h, rb = (double)after.Width / after.Height;
        if (Math.Abs(ra - rb) / ra > 0.02) return (null, new Report(false, 0, 0, "cadrage différent"));

        var scale = (double)Measure / Math.Max(w, h);
        int lw = Math.Max(8, (int)Math.Round(w * scale)), lh = Math.Max(8, (int)Math.Round(h * scale));
        var n = lw * lh;
        var o = Blur(Small(before, lw, lh), lw, lh);
        var r = Blur(Small(after, lw, lh), lw, lh);
        var painted = zone is null ? null : SmallMask(zone, lw, lh);

        // Unchanged spots and the transform, fitted in turn: start from everything, keep what the fit explains.
        var keep = new bool[n];
        for (var i = 0; i < n; i++) keep[i] = painted is null || painted[i] < 0.5f;
        var a = Identity();
        var err = new double[n];
        for (var pass = 0; pass < 5; pass++)
        {
            if (!Fit(r, o, keep, out var fitted)) break;
            a = fitted;
            for (var i = 0; i < n; i++)
            {
                err[i] = Distance(a, r, o, i);
                keep[i] = err[i] < Changed && (painted is null || painted[i] < 0.5f);
            }
        }
        var unchanged = keep.Count(k => k) / (double)n;
        double shift = 0;
        for (var i = 0; i < n; i++) shift += Distance(a, r, r, i);
        shift /= n;
        if (unchanged < MinUnchanged) return (null, new Report(false, unchanged, shift, "presque tout a changé"));
        if (shift > MaxShift) return (null, new Report(false, unchanged, shift, "changement de couleurs voulu"));

        // How much of the result is kept, per spot: 0 = the picture's pixels, 1 = the corrected result; grown a little
        // (the AI's halo around what it changed) and softened.
        var m = new float[n];
        for (var i = 0; i < n; i++)
        {
            var t = (err[i] - Changed * 0.6) / (Changed * 0.6);
            m[i] = (float)Math.Clamp(t, 0, 1);
            if (painted is not null) m[i] = Math.Max(m[i], painted[i]);
        }
        m = Grow(m, lw, lh);
        m = BoxBlur(BoxBlur(m, lw, lh), lw, lh);
        if (!restorePixels) Array.Fill(m, 1f);

        // Full size: the result scaled to the picture, corrected, mixed with the picture through the mask.
        using var big = after.Resize(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new InvalidOperationException("Résultat illisible.");
        using var src = restorePixels ? Rgba(before) : big.Copy();
        using var maskBig = MaskBitmap(m, lw, lh).Resize(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear))!;
        var output = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var ps = src.GetPixelSpan();
        var pr = big.GetPixelSpan();
        var pm = maskBig.GetPixelSpan();
        var po = output.GetPixelSpan();
        for (var p = 0; p < w * h * 4; p += 4)
        {
            var k = pm[p] / 255f;
            float r0 = pr[p] / 255f, g0 = pr[p + 1] / 255f, b0 = pr[p + 2] / 255f;
            for (var c = 0; c < 3; c++)
            {
                var v = (a[c, 0] * r0 + a[c, 1] * g0 + a[c, 2] * b0 + a[c, 3]) * 255;
                var mixed = ps[p + c] * (1 - k) + Math.Clamp(v, 0, 255) * k;
                po[p + c] = (byte)Math.Clamp(Math.Round(mixed), 0, 255);
            }
            po[p + 3] = 255;
        }
        return (output, new Report(true, unchanged, shift, "corrigé"));
    }

    // ------------------------------------------------------------------ helpers

    private static SKBitmap Rgba(SKBitmap b)
    {
        var copy = new SKBitmap(new SKImageInfo(b.Width, b.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(copy);
        canvas.Clear(SKColors.Black);
        canvas.DrawBitmap(b, 0, 0);
        return copy;
    }

    /// <summary>A small averaged copy (mipmaps: every pixel counts), as 0-1 RGB.</summary>
    private static float[] Small(SKBitmap b, int lw, int lh)
    {
        using var image = SKImage.FromBitmap(b);
        using var small = new SKBitmap(new SKImageInfo(lw, lh, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(small))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawImage(image, new SKRect(0, 0, lw, lh), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        var px = small.GetPixelSpan();
        var v = new float[lw * lh * 3];
        for (int i = 0, p = 0; i < lw * lh; i++, p += 4)
        {
            v[i * 3] = px[p] / 255f; v[i * 3 + 1] = px[p + 1] / 255f; v[i * 3 + 2] = px[p + 2] / 255f;
        }
        return v;
    }

    private static float[] SmallMask(SKBitmap zone, int lw, int lh)
    {
        var rgb = Small(zone, lw, lh);
        var m = new float[lw * lh];
        for (var i = 0; i < m.Length; i++) m[i] = Math.Max(rgb[i * 3], Math.Max(rgb[i * 3 + 1], rgb[i * 3 + 2]));
        return m;
    }

    /// <summary>3×3 average of an RGB copy.</summary>
    private static float[] Blur(float[] v, int lw, int lh)
    {
        var o = new float[v.Length];
        for (var y = 0; y < lh; y++)
            for (var x = 0; x < lw; x++)
                for (var c = 0; c < 3; c++)
                {
                    float s = 0; var k = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx < 0 || yy < 0 || xx >= lw || yy >= lh) continue;
                            s += v[(yy * lw + xx) * 3 + c]; k++;
                        }
                    o[(y * lw + x) * 3 + c] = s / k;
                }
        return o;
    }

    private static float[] BoxBlur(float[] m, int lw, int lh)
    {
        var o = new float[m.Length];
        for (var y = 0; y < lh; y++)
            for (var x = 0; x < lw; x++)
            {
                float s = 0; var k = 0;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= lw || yy >= lh) continue;
                        s += m[yy * lw + xx]; k++;
                    }
                o[y * lw + x] = s / k;
            }
        return o;
    }

    private static float[] Grow(float[] m, int lw, int lh)
    {
        var o = new float[m.Length];
        for (var y = 0; y < lh; y++)
            for (var x = 0; x < lw; x++)
            {
                float best = 0;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= lw || yy >= lh) continue;
                        best = Math.Max(best, m[yy * lw + xx]);
                    }
                o[y * lw + x] = best;
            }
        return o;
    }

    private static SKBitmap MaskBitmap(float[] m, int lw, int lh)
    {
        var b = new SKBitmap(new SKImageInfo(lw, lh, SKColorType.Rgba8888, SKAlphaType.Premul));
        var px = b.GetPixelSpan();
        for (int i = 0, p = 0; i < m.Length; i++, p += 4)
        {
            var v = (byte)Math.Clamp(Math.Round(m[i] * 255), 0, 255);
            px[p] = v; px[p + 1] = v; px[p + 2] = v; px[p + 3] = 255;
        }
        return b;
    }

    private static double[,] Identity() => new double[,] { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } };

    /// <summary>Colour distance (0-255) between the transformed spot i of `from` and spot i of `to`.</summary>
    private static double Distance(double[,] a, float[] from, float[] to, int i)
    {
        double s = 0;
        for (var c = 0; c < 3; c++)
        {
            var v = a[c, 0] * from[i * 3] + a[c, 1] * from[i * 3 + 1] + a[c, 2] * from[i * 3 + 2] + a[c, 3];
            var d = (v - to[i * 3 + c]) * 255;
            s += d * d;
        }
        return Math.Sqrt(s);
    }

    /// <summary>
    /// Least squares colour transform (3×3 + offset) taking the kept spots of `from` to `to`, pulled slightly towards
    /// doing nothing so a few spots cannot give a wild one. False when too few spots are kept.
    /// </summary>
    private static bool Fit(float[] from, float[] to, bool[] keep, out double[,] a)
    {
        a = Identity();
        var count = 0;
        var m = new double[4, 4];
        var b = new double[3, 4];
        Span<double> x = stackalloc double[4];
        for (var i = 0; i < keep.Length; i++)
        {
            if (!keep[i]) continue;
            count++;
            x[0] = from[i * 3]; x[1] = from[i * 3 + 1]; x[2] = from[i * 3 + 2]; x[3] = 1;
            for (var j = 0; j < 4; j++)
            {
                for (var k = 0; k < 4; k++) m[j, k] += x[j] * x[k];
                for (var c = 0; c < 3; c++) b[c, j] += x[j] * to[i * 3 + c];
            }
        }
        if (count < 50) return false;
        var lambda = count * 0.002;
        var id = Identity();
        for (var j = 0; j < 4; j++)
        {
            m[j, j] += lambda;
            for (var c = 0; c < 3; c++) b[c, j] += lambda * id[c, j];
        }
        for (var c = 0; c < 3; c++)
        {
            var row = Solve(m, new[] { b[c, 0], b[c, 1], b[c, 2], b[c, 3] });
            if (row is null) return false;
            for (var j = 0; j < 4; j++) a[c, j] = row[j];
        }
        return true;
    }

    private static double[]? Solve(double[,] m0, double[] v)
    {
        var m = (double[,])m0.Clone();
        var x = (double[])v.Clone();
        for (var col = 0; col < 4; col++)
        {
            var pivot = col;
            for (var r = col + 1; r < 4; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            if (Math.Abs(m[pivot, col]) < 1e-12) return null;
            if (pivot != col)
            {
                for (var k = 0; k < 4; k++) (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
                (x[col], x[pivot]) = (x[pivot], x[col]);
            }
            for (var r = 0; r < 4; r++)
            {
                if (r == col) continue;
                var f = m[r, col] / m[col, col];
                for (var k = 0; k < 4; k++) m[r, k] -= f * m[col, k];
                x[r] -= f * x[col];
            }
        }
        for (var r = 0; r < 4; r++) x[r] /= m[r, r];
        return x;
    }
}
