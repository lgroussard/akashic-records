using AkashicRecords.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// Which picture files nothing uses any more (same rules as the phone's data/UnusedMedia.kt):
/// <list type="bullet">
/// <item>a picture and its versions (&lt;root&gt;, &lt;root&gt;.edit-*, see ImageEditing) belong together: while any row
/// names one of them (a row in the bin counts), none of them is deleted (the others are its history);</item>
/// <item><see cref="PurgeTargets"/>: what a removal for good deletes (AkashicBin.Purge): the item's files and every
/// version of them;</item>
/// <item><see cref="SweepTargets"/>: the Archives' files of this computer whose photo was removed for good on another
/// device (that removal arrives as a pulled delete): only files the sync knows (`sync_file`), older than an hour, and
/// never when the database looks empty or when it would take most of the folder at once.</item>
/// </list>
/// </summary>
public static class UnusedMediaFiles
{
    private const string Mark = ".edit-";

    /// <summary>The minimum age of a file the sweep removes: an import, an edit or a download under way is never touched.</summary>
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);

    /// <summary>The columns that may name a file (the sync's file columns).</summary>
    public static readonly (string Table, string Column)[] FileColumns =
    [
        ("Photo", "ImagePath"), ("JournalPhoto", "ImagePath"), ("RefImage", "ImagePath"), ("CanvasElement", "ImagePath"),
        ("Recipe", "CoverImagePath"), ("Artwork", "CoverImagePath"), ("Poem", "ImagePath"), ("WatchlistItem", "CoverImagePath"),
        ("Book", "FilePath"), ("Book", "CoverPath"), ("Ticket", "FilePath"), ("WishItem", "CoverImagePath"),
        ("MusicTrack", "FilePath"), ("MusicTrack", "CoverImagePath"), ("LadderTool", "IconPath"), ("LadderShot", "ImagePath"),
    ];

    public static string Key(string path) => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>"media\archive\abc.jpg.edit-1a2b3c4d.jpg" → "media/archive/abc.jpg": the key every version of a picture shares.</summary>
    public static string RootKey(string path)
    {
        var k = Key(path);
        var cut = k.LastIndexOf('/') + 1;
        var name = k[cut..];
        var i = name.IndexOf(Mark, StringComparison.Ordinal);
        return k[..cut] + (i >= 0 ? name[..i] : name);
    }

    /// <summary>The roots of every file a row names, rows in the bin included. Tables or columns absent are skipped.</summary>
    public static HashSet<string> UsedRoots(SqliteConnection c)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (table, column) in FileColumns.Distinct())
        {
            using (var check = c.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM pragma_table_info($t) WHERE name = $c";
                check.Parameters.AddWithValue("$t", table);
                check.Parameters.AddWithValue("$c", column);
                if (check.ExecuteScalar() is not long n || n == 0) continue;
            }
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT \"{column}\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL AND \"{column}\" <> ''";
            using var r = cmd.ExecuteReader();
            while (r.Read()) roots.Add(RootKey(r.GetString(0)));
        }
        return roots;
    }

    /// <summary>
    /// After a removal for good: <paramref name="files"/> (as the rows named them) and the other versions of each
    /// (<paramref name="near"/> lists the file names of a folder, given as stored: "media\archive\"), minus every
    /// picture some row still uses. Relative paths.
    /// </summary>
    public static List<string> PurgeTargets(IEnumerable<string> files, IReadOnlySet<string> usedRoots, Func<string, IEnumerable<string>> near)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        void Add(string rel) { if (seen.Add(Key(rel))) result.Add(rel); }
        foreach (var f in files.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            var root = RootKey(f);
            if (usedRoots.Contains(root)) continue;
            Add(f);
            var dir = f[..(f.LastIndexOfAny(['/', '\\']) + 1)];
            foreach (var name in near(dir))
                if (RootKey(dir + name) == root) Add(dir + name);
        }
        return result;
    }

    /// <summary>
    /// The files of <paramref name="folder"/> (relative, "media/archive/") to remove on this device: listed by the sync,
    /// named by no row (nor any version of theirs), at least <see cref="MinAge"/> old. <paramref name="files"/> = name
    /// and last write time of each file there. Nothing when the Photo table is empty (a database being restored or
    /// imported) or when more than 20 files and more than half the folder would go at once.
    /// </summary>
    public static List<string> SweepTargets(SqliteConnection c, string folder, IReadOnlyList<(string Name, DateTime Modified)> files, DateTime now)
    {
        if (files.Count == 0) return [];
        long photos;
        var listed = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM Photo";
                photos = cmd.ExecuteScalar() is long n ? n : 0;
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT Path FROM sync_file";
                using var r = cmd.ExecuteReader();
                while (r.Read()) listed.Add(Key(r.GetString(0)));
            }
        }
        catch (SqliteException) { return []; } // no Photo or sync_file table: never synchronised, nothing to judge
        if (photos == 0) return [];
        var used = UsedRoots(c);
        var dir = Key(folder).TrimEnd('/') + "/";
        var gone = files.Where(f =>
                f.Name.Length > 0 && !f.Name.StartsWith('.') && !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                && !f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && now - f.Modified >= MinAge
                && listed.Contains(Key(dir + f.Name)) && !used.Contains(RootKey(dir + f.Name)))
            .Select(f => f.Name).ToList();
        return gone.Count > 20 && gone.Count * 2 > files.Count ? [] : gone;
    }

    /// <summary>
    /// After a sync that deleted rows: removes, from this computer's media\archive folder only (default data, never a
    /// profile), the files <see cref="SweepTargets"/> names. Returns how many went. Never throws.
    /// </summary>
    public static int SweepArchive(SqliteConnectionFactory factory)
    {
        if (AppPaths.InSlot) return 0;
        try
        {
            var folder = Path.GetFullPath(Path.Combine(AppPaths.Base, "media", "archive"));
            if (!Directory.Exists(folder)) return 0;
            var files = new DirectoryInfo(folder).EnumerateFiles().Select(f => (f.Name, f.LastWriteTime)).ToList();
            List<string> gone;
            using (var c = factory.CreateOpenConnection()) gone = SweepTargets(c, "media/archive/", files, DateTime.Now);
            var count = 0;
            foreach (var name in gone)
            {
                var full = Path.GetFullPath(Path.Combine(folder, name));
                if (!string.Equals(Path.GetDirectoryName(full), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(full); count++; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { return 0; }
    }
}
