using System.Security.Cryptography;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// « Garder comme photo à part »: one version of an Archives photo (its original, a step, another try: the files of
/// « Versions ») becomes a photo of its own, linked to the one it came from (Photo.VersionOfId). The phone follows the
/// same rules (android media/ImageEdits.keepApart):
///  - the version's file is COPIED to a fresh name, &lt;base&gt;-&lt;8 hex&gt;&lt;its extension&gt; (&lt;base&gt; = the picture's first
///    name without its extension: abc.jpg.edit-1a2b3c4d.jpg → abc-9f8e7d6c.jpg), never a path used before: the file
///    list of the sync keeps a path once, so a rewritten path would never travel;
///  - that name has no ".edit-" in it: it is not a version of anything, so « Rendre définitif » on the first photo never
///    takes it for one of its files (and a row names it anyway, which that cleaning always spares);
///  - the new row copies the title, description, date and tags, goes into the album chosen (default: the same one),
///    and points at the photo it came from. Deleting either one leaves the other alone.
/// In a profile slot the copy is a keyed file of the slot (MediaStorage.CopyStored), nothing outside it.
/// </summary>
public static class PhotoVersions
{
    public const string KeepApartLabel = "Garder comme photo à part";

    /// <summary>A path next to `versionPath` for its copy: &lt;base&gt;-&lt;8 hex&gt;&lt;extension&gt;, for which `taken` says no.</summary>
    public static string NewSeparatePath(string versionPath, Func<string, bool> taken)
    {
        var cut = versionPath.LastIndexOfAny(['\\', '/']);
        var folder = cut < 0 ? "" : versionPath[..(cut + 1)];
        var name = versionPath[(cut + 1)..];
        var at = name.IndexOf(".edit-", StringComparison.Ordinal);
        var root = at >= 0 ? name[..at] : name;
        var dot = root.LastIndexOf('.');
        var stem = dot > 0 ? root[..dot] : root;
        var extension = Path.GetExtension(name);
        if (string.IsNullOrEmpty(extension)) extension = ".jpg";
        while (true)
        {
            var candidate = folder + stem + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant() + extension;
            if (!taken(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Makes the version at `versionPath` of photo `sourceId` a photo of its own in `albumId` (null = « Sans album »).
    /// Returns the new photo. Throws InvalidOperationException with a message for the user when it cannot be done here.
    /// </summary>
    public static Photo KeepApart(int sourceId, string versionPath, int? albumId)
    {
        var factory = new SqliteConnectionFactory();
        var photos = new PhotoRepository(factory);
        var source = photos.GetById(sourceId) ?? throw new InvalidOperationException("Cette photo n'existe plus.");
        var full = MediaStorage.ResolveFullPath(versionPath);
        if (!DataFiles.Exists(full))
            throw new InvalidOperationException("Cette version n'est pas encore sur cet ordinateur : synchronise puis réessaie.");

        var newPath = NewSeparatePath(versionPath, candidate => DataFiles.Exists(MediaStorage.ResolveFullPath(candidate)) || IsKnownPath(factory, candidate));
        if (AppPaths.InSlot) MediaStorage.CopyStored(versionPath, newPath);
        else
        {
            var target = MediaStorage.ResolveFullPath(newPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            DataFiles.Copy(full, target, overwrite: false);
        }

        var copy = new Photo
        {
            ImagePath = newPath,
            Title = source.Title,
            Description = source.Description,
            TakenDate = source.TakenDate,
            Tags = source.Tags,
            AlbumId = albumId,
            ImportedAt = DateTime.Now,
            VersionOfId = source.Id,
        };
        try
        {
            copy.Id = photos.Add(copy);
        }
        catch
        {
            try { MediaStorage.DeleteFile(newPath); } catch (Exception) { /* the copy stays unused: harmless */ }
            throw;
        }
        return copy;
    }

    // A path some row already names, or that the synchronised file list knows (a file of another device).
    private static bool IsKnownPath(SqliteConnectionFactory factory, string path)
    {
        using var connection = factory.CreateOpenConnection();
        using (var rows = connection.CreateCommand())
        {
            rows.CommandText = "SELECT COUNT(*) FROM Photo WHERE lower(replace(ImagePath, '\\', '/')) = $p;";
            rows.Parameters.AddWithValue("$p", path.Replace('\\', '/').ToLowerInvariant());
            if ((long)rows.ExecuteScalar()! > 0) return true;
        }
        try
        {
            using var files = connection.CreateCommand();
            files.CommandText = "SELECT COUNT(*) FROM sync_file WHERE lower(Path) = $p;";
            files.Parameters.AddWithValue("$p", path.Replace('\\', '/').ToLowerInvariant());
            return (long)files.ExecuteScalar()! > 0;
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return false; } // never synchronised: no sync_file
    }
}
