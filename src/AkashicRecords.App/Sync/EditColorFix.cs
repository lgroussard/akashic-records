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
    /// `asked` (« Rattraper les couleurs », chosen by the user on a picture that drifted over many edits): a looser
    /// measure, no limit on the colour shift, and when the picture changed too much to line up (a new pose, a redrawn
    /// scene), the result still takes the original's colours overall (<see cref="TransferColours"/>), nothing put back.
    /// </summary>
    public static (SKBitmap? Picture, Report Report) Apply(SKBitmap before, SKBitmap after, SKBitmap? zone, bool restorePixels = true, bool asked = false)
    {
        int w = before.Width, h = before.Height;
        double ra = (double)w / h, rb = (double)after.Width / after.Height;
        if (Math.Abs(ra - rb) / ra > 0.02)
        {
            if (!asked) return (null, new Report(false, 0, 0, "cadrage différent"));
            // The picture is a crop of the original (a wider photo): found in it, that part is the original.
            if (Locate(before, after) is { } part)
            {
                using var cut = new SKBitmap();
                if (before.ExtractSubset(cut, part))
                {
                    using var region = cut.Copy();
                    var inPart = Apply(region, after, zone, region.Width >= after.Width * 0.8, asked: true);
                    // Kept only when the picture really lines up with that part; a redrawn pose can match a wrong place.
                    if (inPart.Report.Why == "corrigé") return inPart;
                    inPart.Picture?.Dispose();
                }
            }
            return (TransferColours(before, after), new Report(true, 0, 0, "couleurs seulement"));
        }
        // Without putting pixels back (a reference smaller than the result: its pixels would blur it), the result keeps its size.
        if (!restorePixels) (w, h) = (after.Width, after.Height);

        var scale = (double)Measure / Math.Max(w, h);
        int lw = Math.Max(8, (int)Math.Round(w * scale)), lh = Math.Max(8, (int)Math.Round(h * scale));
        var n = lw * lh;
        var o = Blur(Small(before, lw, lh), lw, lh);
        var r = Blur(Small(after, lw, lh), lw, lh);
        var painted = zone is null ? null : SmallMask(zone, lw, lh);

        var changed = asked ? 22.0 : Changed;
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
                keep[i] = err[i] < changed && (painted is null || painted[i] < 0.5f);
            }
        }
        var unchanged = keep.Count(k => k) / (double)n;
        double shift = 0;
        for (var i = 0; i < n; i++) shift += Distance(a, r, r, i);
        shift /= n;
        if (unchanged < MinUnchanged)
            return asked ? (TransferColours(before, after), new Report(true, unchanged, shift, "couleurs seulement")) : (null, new Report(false, unchanged, shift, "presque tout a changé"));
        if (shift > MaxShift && !asked) return (null, new Report(false, unchanged, shift, "changement de couleurs voulu"));

        // How much of the result is kept, per spot: 0 = the picture's pixels, 1 = the corrected result; grown a little
        // (the AI's halo around what it changed) and softened.
        var m = new float[n];
        for (var i = 0; i < n; i++)
        {
            var t = (err[i] - changed * 0.6) / (changed * 0.6);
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

    /// <summary>
    /// Where `picture` (a crop, then edited) sits in `reference` (the wider original), or null when no place matches
    /// well enough. Brightness patterns compared with normalised correlation (the AI's colour cast does not matter), all
    /// places and sizes on small copies, then refined on larger ones.
    /// </summary>
    public static SKRectI? Locate(SKBitmap reference, SKBitmap picture)
    {
        var aspect = (double)picture.Width / picture.Height;
        (double Score, double X, double Y, double H) best = (-2, 0, 0, 0); // in reference fractions (x, y, height)
        foreach (var side in new[] { 96, 192, 384 })
        {
            var scale = (double)side / Math.Max(reference.Width, reference.Height);
            int rw = Math.Max(8, (int)(reference.Width * scale)), rh = Math.Max(8, (int)(reference.Height * scale));
            var r = GrayOf(reference, rw, rh);
            var coarse = side == 96;
            // Sizes: from a quarter of the reference's height to all of it (coarse), or around the best found (refine).
            var heights = new List<int>();
            if (coarse) for (var th = rh / 4.0; th <= rh; th *= 1.05) heights.Add((int)th);
            else for (var d = -2; d <= 2; d++) heights.Add((int)Math.Round(best.H * rh * Math.Pow(1.02, d)));
            foreach (var th in heights.Distinct())
            {
                var tw = (int)Math.Round(th * aspect);
                if (tw < 6 || th < 6 || tw > rw || th > rh) continue;
                var t = GrayOf(picture, tw, th);
                Normalise(t);
                int x0 = 0, x1 = rw - tw, y0 = 0, y1 = rh - th;
                if (!coarse)
                {
                    int cx = (int)Math.Round(best.X * rw), cy = (int)Math.Round(best.Y * rh);
                    x0 = Math.Max(0, cx - 3); x1 = Math.Min(rw - tw, cx + 3); y0 = Math.Max(0, cy - 3); y1 = Math.Min(rh - th, cy + 3);
                }
                var step = Math.Max(1, Math.Min(tw, th) / 24); // a few hundred samples of the template are enough
                for (var y = y0; y <= y1; y++)
                    for (var x = x0; x <= x1; x++)
                    {
                        double sr = 0, srr = 0, srt = 0; var k = 0;
                        for (var j = 0; j < th; j += step)
                            for (var i = 0; i < tw; i += step)
                            {
                                double a = r[(y + j) * rw + x + i], b = t[j * tw + i];
                                sr += a; srr += a * a; srt += a * b; k++;
                            }
                        var mean = sr / k;
                        var sd = Math.Sqrt(Math.Max(1e-9, srr / k - mean * mean));
                        var score = srt / k / sd; // the template has mean 0 and spread 1
                        if (score > best.Score) best = (score, (double)x / rw, (double)y / rh, (double)th / rh);
                    }
            }
            if (coarse && best.Score < 0.3) return null;
        }
        if (best.Score < 0.45) return null;
        int height = (int)Math.Round(best.H * reference.Height), width = (int)Math.Round(height * aspect);
        int left = Math.Clamp((int)Math.Round(best.X * reference.Width), 0, reference.Width - width);
        int top = Math.Clamp((int)Math.Round(best.Y * reference.Height), 0, reference.Height - height);
        return width < 8 || height < 8 ? null : SKRectI.Create(left, top, width, height);
    }

    private static float[] GrayOf(SKBitmap b, int w, int h)
    {
        var v = Small(b, w, h);
        var g = new float[w * h];
        for (var i = 0; i < g.Length; i++) g[i] = 0.3f * v[i * 3] + 0.59f * v[i * 3 + 1] + 0.11f * v[i * 3 + 2];
        return g;
    }

    private static void Normalise(float[] t)
    {
        double s = 0, ss = 0;
        foreach (var v in t) { s += v; ss += v * v; }
        var mean = s / t.Length;
        var sd = Math.Sqrt(Math.Max(1e-9, ss / t.Length - mean * mean));
        for (var i = 0; i < t.Length; i++) t[i] = (float)((t[i] - mean) / sd);
    }

    /// <summary>
    /// The result with the original's colours overall, for pictures that no longer line up with it: in Lab, each
    /// channel of the result takes the original's mean and spread (ratio of spreads kept between 0.5 and 2), at the
    /// result's size. It cannot know which colours changed on purpose, so a new red dress pulls the average a little.
    /// </summary>
    private static SKBitmap TransferColours(SKBitmap before, SKBitmap after)
    {
        static (double[] Mean, double[] Std) Stats(SKBitmap b)
        {
            var scale = (double)Measure * 2 / Math.Max(b.Width, b.Height);
            var v = Small(b, Math.Max(8, (int)(b.Width * scale)), Math.Max(8, (int)(b.Height * scale)));
            var n = v.Length / 3;
            var sum = new double[3];
            var sq = new double[3];
            for (var i = 0; i < n; i++)
            {
                var lab = ToLab(v[i * 3], v[i * 3 + 1], v[i * 3 + 2]);
                for (var c = 0; c < 3; c++) { sum[c] += lab[c]; sq[c] += lab[c] * lab[c]; }
            }
            var mean = new double[3];
            var std = new double[3];
            for (var c = 0; c < 3; c++)
            {
                mean[c] = sum[c] / n;
                std[c] = Math.Sqrt(Math.Max(1e-6, sq[c] / n - mean[c] * mean[c]));
            }
            return (mean, std);
        }
        var (mo, so) = Stats(before);
        var (mr, sr) = Stats(after);
        var gain = new double[3];
        for (var c = 0; c < 3; c++) gain[c] = Math.Clamp(so[c] / sr[c], 0.5, 2);

        using var src = Rgba(after);
        var output = new SKBitmap(new SKImageInfo(after.Width, after.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var ps = src.GetPixelSpan();
        var po = output.GetPixelSpan();
        for (var p = 0; p < ps.Length; p += 4)
        {
            var lab = ToLab(ps[p] / 255f, ps[p + 1] / 255f, ps[p + 2] / 255f);
            for (var c = 0; c < 3; c++) lab[c] = (lab[c] - mr[c]) * gain[c] + mo[c];
            var (r, g, b) = FromLab(lab[0], lab[1], lab[2]);
            po[p] = r; po[p + 1] = g; po[p + 2] = b; po[p + 3] = 255;
        }
        return output;
    }

    private static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double Gamma(double c) => c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    private static double[] ToLab(double r, double g, double b)
    {
        r = Linear(r); g = Linear(g); b = Linear(b);
        var x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047;
        var y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        var z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double fx = F(x), fy = F(y), fz = F(z);
        return [116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz)];
    }

    private static (byte R, byte G, byte B) FromLab(double l, double a, double bb)
    {
        var fy = (l + 16) / 116;
        var fx = fy + a / 500;
        var fz = fy - bb / 200;
        static double Inv(double t) => t * t * t > 0.008856 ? t * t * t : (t - 16.0 / 116) / 7.787;
        double x = Inv(fx) * 0.95047, y = Inv(fy), z = Inv(fz) * 1.08883;
        var r = 3.2406 * x - 1.5372 * y - 0.4986 * z;
        var g = -0.9689 * x + 1.8758 * y + 0.0415 * z;
        var b = 0.0557 * x - 0.2040 * y + 1.0570 * z;
        static byte To(double v) => (byte)Math.Clamp(Math.Round(Gamma(Math.Clamp(v, 0, 1)) * 255), 0, 255);
        return (To(r), To(g), To(b));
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
