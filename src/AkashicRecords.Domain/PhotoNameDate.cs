using System.Text.RegularExpressions;

namespace AkashicRecords.Domain;

/// <summary>
/// When a photo was taken, read from its original file name, for pictures that carry no date inside (screenshots,
/// pictures saved from a messaging app): « IMG_20240512_143322 », « PXL_20240512_143322123 », « IMG-20240512-WA0001 »,
/// « Screenshot_2024-05-12-14-33-22 », « 2024-05-12 14.33.22 ». The date inside the picture (EXIF) wins when there is
/// one; this is the fallback. The phone has the same rule (archives/PhotoNameDate.kt); both pass tests/photo-name-dates.tsv.
/// </summary>
public static class PhotoNameDate
{
    // A year 1990-2099, month, day — compact or with - _ . between — then optionally a time after a separator.
    private static readonly Regex Pattern = new(
        @"(?<![A-Za-z0-9])((?:19|20)\d{2})[-_.]?(0[1-9]|1[0-2])[-_.]?(0[1-9]|[12]\d|3[01])" +
        @"(?:[ _\-T.]+(?:at\s+|à\s+)?([01]\d|2[0-3])[-_.:h]?([0-5]\d)[-_.:m]?([0-5]\d)\d{0,3})?(?![0-9])",
        RegexOptions.IgnoreCase);

    /// <param name="fileName">The original name, with or without its extension.</param>
    public static DateTime? Parse(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        foreach (Match m in Pattern.Matches(name))
        {
            int Part(int g) => int.Parse(m.Groups[g].Value);
            var (y, mo, d) = (Part(1), Part(2), Part(3));
            if (y < 1990 || d > DateTime.DaysInMonth(y, mo)) continue;
            return m.Groups[4].Success ? new DateTime(y, mo, d, Part(4), Part(5), Part(6)) : new DateTime(y, mo, d);
        }
        return null;
    }
}
