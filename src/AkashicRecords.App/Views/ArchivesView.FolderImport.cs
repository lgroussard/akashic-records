using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// In a profile slot: an album takes a whole prepared folder at once. Each picture comes with an optional note
// (same name, .txt, kept as the photo's description) and an optional zone picture (masks\same name.png: white is
// kept, black is set aside), which travels inside the stored picture as a PNG text chunk named "mask" (base64 PNG),
// so it follows the picture through sync with no other file. Everything is read and prepared in memory.
public partial class ArchivesView
{
    private static readonly HashSet<string> FolderPictureExtensions =
        new([".png", ".jpg", ".jpeg", ".webp", ".bmp"], StringComparer.OrdinalIgnoreCase);

    private void ImportFolderIntoAlbum(int albumId)
    {
        var dialog = new OpenFolderDialog { Title = "Dossier à importer" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var folder = dialog.FolderName;

        var pictures = Directory.EnumerateFiles(folder)
            .Where(f => FolderPictureExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (pictures.Count == 0)
        {
            MessageBox.Show("Aucune image dans ce dossier.", "Importer un dossier");
            return;
        }

        var failed = new List<string>();
        var withNote = 0;
        var withZones = 0;
        foreach (var picture in pictures)
        {
            try
            {
                var stem = Path.GetFileNameWithoutExtension(picture);
                var notePath = Path.Combine(folder, stem + ".txt");
                var note = File.Exists(notePath) ? File.ReadAllText(notePath, Encoding.UTF8).Trim() : string.Empty;
                var zonesPath = Path.Combine(folder, "masks", stem + ".png");

                var bytes = File.ReadAllBytes(picture);
                var extension = Path.GetExtension(picture).ToLowerInvariant();
                if (File.Exists(zonesPath) && !IsAllWhite(zonesPath))
                {
                    if (extension != ".png") { bytes = ToPng(bytes); extension = ".png"; }
                    bytes = PngText.With(bytes, "mask", Convert.ToBase64String(File.ReadAllBytes(zonesPath)));
                    withZones++;
                }
                if (note.Length > 0) withNote++;

                var relative = _mediaStorage.ImportArchiveFromBytes(bytes, extension);
                _photoRepo.Add(new Photo
                {
                    ImagePath = relative,
                    Title = stem,
                    Description = note,
                    AlbumId = albumId,
                    ImportedAt = DateTime.Now
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
            {
                failed.Add(Path.GetFileName(picture));
            }
        }

        var message = $"{pictures.Count - failed.Count} image(s) importée(s), {withNote} avec une note, {withZones} avec des zones.";
        if (failed.Count > 0) message += $"\n\nNon importées : {string.Join(", ", failed)}";
        MessageBox.Show(message, "Importer un dossier");
        RefreshGrid();
        BuildAlbumList();
    }

    private static bool IsAllWhite(string path)
    {
        var frame = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        var gray = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Gray8, null, 0);
        var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
        gray.CopyPixels(pixels, gray.PixelWidth, 0);
        return pixels.All(p => p >= 250);
    }

    private static byte[] ToPng(byte[] source)
    {
        using var input = new MemoryStream(source);
        var frame = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}

/// <summary>Adds or reads a tEXt chunk of a PNG file, in memory.</summary>
internal static class PngText
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static byte[] With(byte[] png, string key, string value)
    {
        if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(Signature)) throw new FileFormatException("not a PNG");
        var data = Encoding.Latin1.GetBytes(key + "\0" + value);
        var chunk = new byte[12 + data.Length];
        WriteBigEndian(chunk, 0, (uint)data.Length);
        Encoding.ASCII.GetBytes("tEXt", 0, 4, chunk, 4);
        data.CopyTo(chunk, 8);
        WriteBigEndian(chunk, 8 + data.Length, Crc(chunk.AsSpan(4, 4 + data.Length)));

        // Insert right before IEND (the last 12 bytes of a well-formed PNG).
        var iend = png.Length - 12;
        if (Encoding.ASCII.GetString(png, iend + 4, 4) != "IEND") throw new FileFormatException("PNG without IEND at the end");
        var result = new byte[png.Length + chunk.Length];
        png.AsSpan(0, iend).CopyTo(result);
        chunk.CopyTo(result, iend);
        png.AsSpan(iend).CopyTo(result.AsSpan(iend + chunk.Length));
        return result;
    }

    public static string? Read(byte[] png, string key)
    {
        var at = 8;
        while (at + 12 <= png.Length)
        {
            var length = (int)((uint)png[at] << 24 | (uint)png[at + 1] << 16 | (uint)png[at + 2] << 8 | png[at + 3]);
            var type = Encoding.ASCII.GetString(png, at + 4, 4);
            if (type == "tEXt" && at + 8 + length <= png.Length)
            {
                var text = Encoding.Latin1.GetString(png, at + 8, length);
                var zero = text.IndexOf('\0');
                if (zero > 0 && text[..zero] == key) return text[(zero + 1)..];
            }
            if (type == "IEND") break;
            at += 12 + length;
        }
        return null;
    }

    private static void WriteBigEndian(byte[] buffer, int at, uint value)
    {
        buffer[at] = (byte)(value >> 24); buffer[at + 1] = (byte)(value >> 16);
        buffer[at + 2] = (byte)(value >> 8); buffer[at + 3] = (byte)value;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in bytes) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
