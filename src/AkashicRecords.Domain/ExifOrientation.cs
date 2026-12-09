namespace AkashicRecords.Domain;

/// <summary>
/// The EXIF orientation tag (0x0112, 1..8) of a JPEG, read from its first bytes without decoding the picture.
/// 1 (upright) when there is none or the bytes are not a JPEG. The phone's twin is media/ExifTurn.kt.
/// </summary>
public static class ExifOrientation
{
    /// <summary>How many leading bytes are enough to find the tag (APP1 sits at the start of the file).</summary>
    public const int HeaderBytes = 128 * 1024;

    public static int Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return 1;
        var pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF) return 1;
            var marker = data[pos + 1];
            if (marker == 0xFF) { pos++; continue; }
            if (marker is 0xD9 or 0xDA) return 1; // end of image / start of scan: no EXIF before the pixels
            var length = (data[pos + 2] << 8) | data[pos + 3];
            if (length < 2) return 1;
            var start = pos + 4;
            if (marker == 0xE1 && start + 6 <= data.Length && data[start] == (byte)'E' && data[start + 1] == (byte)'x'
                && data[start + 2] == (byte)'i' && data[start + 3] == (byte)'f' && data[start + 4] == 0 && data[start + 5] == 0)
            {
                var end = Math.Min(data.Length, pos + 2 + length);
                return ReadTiff(data[(start + 6)..end]);
            }
            pos += 2 + length;
        }
        return 1;
    }

    private static int ReadTiff(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return 1;
        bool little;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I') little = true;
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M') little = false;
        else return 1;
        var ifd = U32(tiff, 4, little);
        if (ifd < 8 || ifd + 2 > tiff.Length) return 1;
        var count = U16(tiff, (int)ifd, little);
        for (var i = 0; i < count; i++)
        {
            var entry = (int)ifd + 2 + i * 12;
            if (entry + 12 > tiff.Length) return 1;
            if (U16(tiff, entry, little) != 0x0112) continue;
            var value = U16(tiff, entry + 8, little);
            return value is >= 1 and <= 8 ? value : 1;
        }
        return 1;
    }

    private static int U16(ReadOnlySpan<byte> b, int at, bool little) => little ? b[at] | (b[at + 1] << 8) : (b[at] << 8) | b[at + 1];

    private static long U32(ReadOnlySpan<byte> b, int at, bool little) => little
        ? b[at] | ((long)b[at + 1] << 8) | ((long)b[at + 2] << 16) | ((long)b[at + 3] << 24)
        : ((long)b[at] << 24) | ((long)b[at + 1] << 16) | ((long)b[at + 2] << 8) | b[at + 3];

    /// <summary>Quarter turns clockwise that make the picture upright (the mirrored orientations turn like their
    /// nearest rotation; a mirror alone is left as is).</summary>
    public static int QuarterTurns(int orientation) => orientation switch
    {
        3 or 4 => 2,
        5 or 6 => 1,
        7 or 8 => 3,
        _ => 0,
    };
}
