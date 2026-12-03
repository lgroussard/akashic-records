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
        // Overwritten first, renamed only after: a file another program holds open (ComfyUI keeps a style file mapped)
        // fails before anything moves, so it keeps its own name and the next sweep finds it. Renaming first left such
        // files behind for good under a random name no sweep knew (2026-12-03: 98 style copies found in clear).
        string? hidden = null;
        try
        {
            if (!System.IO.File.Exists(path)) return true;
            System.IO.File.SetAttributes(path, FileAttributes.Normal);
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var zeros = new byte[1 << 20];
                for (long left = s.Length; left > 0; left -= zeros.Length) s.Write(zeros, 0, (int)Math.Min(left, zeros.Length));
                s.Flush(flushToDisk: true);
                s.SetLength(0);
            }
            hidden = Path.Combine(Path.GetDirectoryName(path)!, RandomName());
            System.IO.File.Move(path, hidden);
            System.IO.File.Delete(hidden);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var p in new[] { hidden, path })
                if (p is not null)
                    try { System.IO.File.Delete(p); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return !System.IO.File.Exists(path) && (hidden is null || !System.IO.File.Exists(hidden));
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
