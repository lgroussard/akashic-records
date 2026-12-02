using System.Security.Cryptography;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// Deletes temporary files so the disk index keeps neither their name nor their content: each file is overwritten
/// with zeros (small files live inside the index record itself), renamed to a random name, then deleted.
/// Folders are emptied the same way and renamed before they go. Never throws.
/// </summary>
public static class Wipe
{
    public static bool File(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return true;
            System.IO.File.SetAttributes(path, FileAttributes.Normal);
            var hidden = Path.Combine(Path.GetDirectoryName(path)!, RandomName());
            System.IO.File.Move(path, hidden);
            using (var s = new FileStream(hidden, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var zeros = new byte[1 << 20];
                for (long left = s.Length; left > 0; left -= zeros.Length) s.Write(zeros, 0, (int)Math.Min(left, zeros.Length));
                s.Flush(flushToDisk: true);
                s.SetLength(0);
            }
            System.IO.File.Delete(hidden);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { System.IO.File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return !System.IO.File.Exists(path);
        }
    }

    public static bool Folder(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return true;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File(f);
            var hidden = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir))!, RandomName());
            try { Directory.Move(dir, hidden); dir = hidden; } catch (IOException) { }
            foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length).ToList())
                try { Directory.Move(sub, Path.Combine(Path.GetDirectoryName(sub)!, RandomName())); } catch (IOException) { }
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return !Directory.Exists(dir); }
    }

    private static string RandomName() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
}
