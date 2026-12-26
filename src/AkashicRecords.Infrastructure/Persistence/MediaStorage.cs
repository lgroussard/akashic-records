using System.Collections.Concurrent;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.Infrastructure.Persistence;

// Copies user-picked media files into <exe folder>\media\... so they travel with the portable app folder.
// In a profile slot the same relative paths are kept in the database, but the files live under keyed names and
// keyed content (AppPaths.File, DataFiles); since their names say nothing, the slot database keeps the list of
// stored relative paths (file_index) for the few callers that look a folder through.
public sealed class MediaStorage
{
    // Returns a path relative to the exe folder, suitable for storing in the db.
    public string ImportCover(string sourceFilePath) => Import(sourceFilePath, "covers");

    // Stores in-memory bytes (e.g. a web-fetched cover) into the media folder.
    public string ImportCoverFromBytes(byte[] data, string extension)
    {
        if (AppPaths.InSlot)
        {
            var relative = Path.Combine("media", "covers", $"{Guid.NewGuid():N}{extension}");
            WriteBytes(relative, data);
            return relative;
        }
        var folder = Path.Combine(AppContext.BaseDirectory, "media", "covers");
        Directory.CreateDirectory(folder);
        var fileName = $"{Guid.NewGuid():N}{extension}";
        File.WriteAllBytes(Path.Combine(folder, fileName), data);
        return Path.Combine("media", "covers", fileName);
    }

    // Photo archive bytes prepared in memory (folder import): stored like ImportArchivePhoto, nothing else on disk.
    public string ImportArchiveFromBytes(byte[] data, string extension) => ImportBytes(data, extension, "archive");

    // A recipe's cover cut out of a screenshot.
    public string ImportRecipePhotoFromBytes(byte[] data, string extension) => ImportBytes(data, extension, "recipes");

    private static string ImportBytes(byte[] data, string extension, string subfolder)
    {
        var relative = Path.Combine("media", subfolder, $"{Guid.NewGuid():N}{extension}");
        if (AppPaths.InSlot)
        {
            WriteBytes(relative, data);
            return relative;
        }
        var full = Path.Combine(AppContext.BaseDirectory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
        return relative;
    }

    // Canvas images live in their own media subfolder per the spec's proposed folder layout.
    public string ImportArtwork(string sourceFilePath) => Import(sourceFilePath, "artwork");

    // Personal journal photos, per the spec's proposed media/photos folder layout.
    public string ImportJournalPhoto(string sourceFilePath) => Import(sourceFilePath, "photos");

    public string ImportRecipePhoto(string sourceFilePath) => Import(sourceFilePath, "recipes");

    public string ImportPoemImage(string sourceFilePath) => Import(sourceFilePath, "poetry");

    // Photo archive images, per the spec's proposed media/archive folder layout.
    public string ImportArchivePhoto(string sourceFilePath) => Import(sourceFilePath, "archive");

    // « Séance de croquis » (Références): the photo of the sheet.
    public string ImportSketchSheet(string sourceFilePath) => Import(sourceFilePath, "sketches");

    // Style files (profile slot): streamed in encrypted, large files included.
    public string ImportStyleFile(string sourceFilePath) => Import(sourceFilePath, "styles");

    // Per-track cover images for the music library (mp3 metadata isn't read, so covers are user-set).
    public string ImportMusicCover(string sourceFilePath) => Import(sourceFilePath, "musiccovers");

    private static string Import(string sourceFilePath, string subfolder)
    {
        if (AppPaths.InSlot)
        {
            var relative = Path.Combine("media", subfolder, $"{Guid.NewGuid():N}{Path.GetExtension(sourceFilePath)}");
            var full = ResolveFullPath(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            DataFiles.CopyIn(sourceFilePath, full);
            Register(relative);
            return relative;
        }

        var folder = Path.Combine(AppContext.BaseDirectory, "media", subfolder);
        Directory.CreateDirectory(folder);

        var fileName = $"{Guid.NewGuid():N}{Path.GetExtension(sourceFilePath)}";
        File.Copy(sourceFilePath, Path.Combine(folder, fileName));
        return Path.Combine("media", subfolder, fileName);
    }

    // Full paths handed out in a slot, back to the relative path they stand for (their names are keyed).
    private static readonly ConcurrentDictionary<string, string> StoredPaths = new(StringComparer.OrdinalIgnoreCase);

    public static string ResolveFullPath(string relativePath)
    {
        if (!AppPaths.InSlot) return Path.Combine(AppContext.BaseDirectory, relativePath);
        var full = AppPaths.File(relativePath);
        if (!Path.IsPathRooted(relativePath)) StoredPaths[full] = relativePath;
        return full;
    }

    /// <summary>The relative path a full path was resolved from (in a slot), else the full path itself.</summary>
    public static string StoredPathOf(string fullPath) => AppPaths.InSlot && StoredPaths.TryGetValue(fullPath, out var relative) ? relative : fullPath;

    /// <summary>The file name the picture has in the app (its extension, its edit markers), whatever its name on disk.</summary>
    public static string DisplayName(string fullPath) => Path.GetFileName(StoredPathOf(fullPath));

    /// <summary>The content of a stored file (relative or full path), decrypted in a slot.</summary>
    public static Stream OpenRead(string path) => DataFiles.OpenRead(ResolveFullPath(path));

    public static byte[] ReadAllBytes(string path) => DataFiles.ReadAllBytes(ResolveFullPath(path));

    /// <summary>Writes a stored file at a relative path (keyed in a slot).</summary>
    public static void WriteBytes(string relativePath, byte[] data)
    {
        var full = ResolveFullPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        DataFiles.WriteAllBytes(full, data);
        Register(relativePath);
    }

    /// <summary>Copies a stored file to another relative path.</summary>
    public static void CopyStored(string fromRelative, string toRelative)
    {
        var to = ResolveFullPath(toRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        DataFiles.Copy(ResolveFullPath(fromRelative), to, overwrite: false); // same key: the stored bytes stay valid
        Register(toRelative);
    }

    /// <summary>In a slot: the stored relative paths that are in `folder` (its form as stored, ending with a separator,
    /// or empty) and whose name starts with `namePrefix`, as folder + name.</summary>
    public static List<string> ListStored(string folder, string namePrefix)
    {
        var result = new List<string>();
        if (!AppPaths.InSlot) return result;
        var key = Normalise(folder);
        using var connection = new SqliteConnectionFactory().CreateOpenConnection();
        EnsureIndex(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path FROM file_index;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var stored = reader.GetString(0);
            var normalised = Normalise(stored);
            var cut = normalised.LastIndexOf('/') + 1;
            if (normalised[..cut] != key) continue;
            var name = stored[cut..];
            if (name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)) result.Add(folder + name);
        }
        return result;
    }

    public static void DeleteFile(string relativePath)
    {
        var fullPath = ResolveFullPath(relativePath);
        DataFiles.Delete(fullPath); // in a slot, the hub's copy too (SlotObjects)
        if (AppPaths.InSlot) Unregister(relativePath);
    }

    private static string Normalise(string path) => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    private static bool _indexReady;

    private static void EnsureIndex(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        if (_indexReady) return;
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS file_index (key TEXT PRIMARY KEY, path TEXT NOT NULL);";
        command.ExecuteNonQuery();
        _indexReady = true;
    }

    /// <summary>Records a stored file written directly at ResolveFullPath(relativePath) (see ListStored).</summary>
    public static void NoteStored(string relativePath) => Register(relativePath);

    private static void Register(string relativePath)
    {
        if (!AppPaths.InSlot) return;
        using var connection = new SqliteConnectionFactory().CreateOpenConnection();
        EnsureIndex(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO file_index (key, path) VALUES ($k, $p);";
        command.Parameters.AddWithValue("$k", Normalise(relativePath));
        command.Parameters.AddWithValue("$p", relativePath);
        command.ExecuteNonQuery();
        SlotObjects.NotePending(relativePath);
    }

    private static void Unregister(string relativePath)
    {
        using var connection = new SqliteConnectionFactory().CreateOpenConnection();
        EnsureIndex(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM file_index WHERE key = $k;";
        command.Parameters.AddWithValue("$k", Normalise(relativePath));
        command.ExecuteNonQuery();
    }
}
