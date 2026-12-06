using System.Globalization;
using System.Windows.Media;

namespace AkashicRecords.App.Themes;

/// <summary>
/// The colour rules of « Personnalisation » (docs/look-tweaks/SPEC.md §4–5), the same formulas as the phone's: mixing,
/// WCAG contrast, the tones derived from the user's page / main colour / ink / cards, the refusal of unreadable pairs, and
/// the palette taken from a photo.
/// </summary>
public static class LookColors
{
    public static readonly Color White = Color.FromRgb(0xFF, 0xFF, 0xFF);
    public static readonly Color NearBlack = Color.FromRgb(0x1A, 0x1A, 0x1A);

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static double Channel(byte c)
    {
        var s = c / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    public static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>The last step of mix(ink, page, t) (t = 0, 0.02, …) whose contrast against the page stays at or above
    /// <paramref name="target"/>.</summary>
    public static Color TowardPage(Color ink, Color page, double target)
    {
        var best = ink;
        for (var t = 0.02; t <= 1.0001; t += 0.02)
        {
            var c = Mix(ink, page, t);
            if (Contrast(c, page) < target) break;
            best = c;
        }
        return best;
    }

    public static Color OnAccent(Color accent) => Contrast(White, accent) >= Contrast(NearBlack, accent) ? White : NearBlack;

    /// <summary>The main colour as text on the page: moved toward the ink until it reads (4.5:1).</summary>
    public static Color AccentText(Color accent, Color page, Color ink)
    {
        for (var t = 0.0; t <= 1.0001; t += 0.05)
        {
            var c = Mix(accent, ink, t);
            if (Contrast(c, page) >= 4.5) return c;
        }
        return ink;
    }

    /// <summary>Null when the pair is readable; otherwise the message the editor shows (§4 refusal).</summary>
    public static string? Refusal(Color page, Color ink, Color accent)
    {
        if (Contrast(ink, page) < 7) return Luminance(page) > 0.5
            ? "Pas assez lisible : choisis une encre plus foncée ou un fond plus clair."
            : "Pas assez lisible : choisis une encre plus claire ou un fond plus foncé.";
        if (Contrast(OnAccent(accent), accent) < 4.5) return "Pas assez lisible : le texte des boutons ne ressortirait pas sur cette couleur principale.";
        return null;
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color? Parse(string? value)
    {
        if (value is not { Length: 7 } || value[0] != '#') return null;
        return uint.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : null;
    }

    private static (double H, double S, double L) Hsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2;
        if (max - min < 1e-9) return (0, 0, l);
        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        return (0, s, l);
    }

    /// <summary>
    /// §5: page, ink and main colour taken from a picture's pixels (BGRA bytes, as a WPF Bgra32 bitmap gives them), then
    /// made readable. <paramref name="dark"/> = colours for the dark theme.
    /// </summary>
    public static (Color Page, Color Ink, Color Accent) FromPhoto(byte[] bgra, bool dark)
    {
        var counts = new Dictionary<int, (int N, long R, long G, long B)>();
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 128) continue;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            var bucket = (r >> 4) << 8 | (g >> 4) << 4 | (b >> 4);
            counts.TryGetValue(bucket, out var e);
            counts[bucket] = (e.N + 1, e.R + r, e.G + g, e.B + b);
        }
        var top = counts.Values.OrderByDescending(e => e.N).Take(8)
            .Select(e => Color.FromRgb((byte)(e.R / e.N), (byte)(e.G / e.N), (byte)(e.B / e.N))).ToList();
        if (top.Count == 0) top.Add(Color.FromRgb(0x80, 0x80, 0x80));
        var byLight = top.OrderBy(c => Hsl(c).L).ToList();
        Color page, ink;
        if (!dark)
        {
            var light = byLight.LastOrDefault(c => Hsl(c).L >= 0.85);
            page = light != default ? light : Mix(byLight[^1], White, 0.8);
            ink = Mix(byLight[0], Color.FromRgb(0, 0, 0), 0.6);
        }
        else
        {
            var deep = byLight.FirstOrDefault(c => Hsl(c).L <= 0.15);
            page = deep != default ? deep : Mix(byLight[0], Color.FromRgb(0, 0, 0), 0.8);
            ink = Mix(byLight[^1], White, 0.6);
        }
        var mid = top.Where(c => Hsl(c).L is >= 0.3 and <= 0.65).OrderByDescending(c => Hsl(c).S).ToList();
        var accent = mid.Count > 0 ? mid[0] : top.OrderByDescending(c => Hsl(c).S).First();
        if (Contrast(ink, page) < 7) ink = dark ? White : Color.FromRgb(0, 0, 0);
        if (Contrast(OnAccent(accent), accent) < 4.5) accent = Mix(accent, dark ? White : Color.FromRgb(0, 0, 0), 0.35);
        return (page, ink, accent);
    }
}
