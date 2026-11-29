using System.Security.Principal;
using System.Text;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>One deleted file or folder of the Windows Recycle Bin: its $I record (where it was, when, how big) and its
/// $R content (the file itself, under a made-up name keeping its extension).</summary>
public sealed record RecycleBinItem(string InfoPath, string DataPath, string OriginalPath, long Size, DateTime DeletedAt, bool IsFolder)
{
    public string Name => Path.GetFileName(OriginalPath.TrimEnd('\\'));
}

/// <summary>
/// The Windows Recycle Bin read and changed straight from its folders (no Shell): on every fixed drive,
/// <c>X:\$Recycle.Bin\&lt;user SID&gt;\</c> holds a pair per deleted item, <c>$Ixxxxxx.ext</c> (its record) and
/// <c>$Rxxxxxx.ext</c> (its content). Record, Windows 10+ (version 2): 8 bytes version, 8 size, 8 FILETIME of the
/// deletion, 4 length of the path in characters (with its ending NUL), the path in UTF-16. Vista to 8 (version 1): the
/// same first 24 bytes, then the path in a fixed 520 bytes. Restoring moves $R back where it was and drops $I; deleting
/// for good removes both. Explorer reads the same folders, so its own view of the bin agrees.
/// </summary>
public static class RecycleBin
{
    /// <summary>The bins of the current user, one per fixed drive that has one.</summary>
    public static IReadOnlyList<string> Folders()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid is null) return Array.Empty<string>();
        var found = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                var folder = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (Directory.Exists(folder)) found.Add(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>Every item of the current user's bins, the latest deleted first.</summary>
    public static List<RecycleBinItem> List() =>
        Folders().SelectMany(ListFolder).OrderByDescending(i => i.DeletedAt).ToList();

    /// <summary>The items of one bin folder (records whose content is gone are skipped).</summary>
    public static IEnumerable<RecycleBinItem> ListFolder(string folder)
    {
        string[] infos;
        try { infos = Directory.GetFiles(folder, "$I*"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var info in infos)
        {
            RecycleBinItem? item = null;
            try
            {
                var name = Path.GetFileName(info);
                var data = Path.Combine(folder, "$R" + name[2..]);
                var isFolder = Directory.Exists(data);
                if (!isFolder && !File.Exists(data)) continue;
                if (ParseInfo(File.ReadAllBytes(info)) is { } r) item = new RecycleBinItem(info, data, r.Path, r.Size, r.DeletedAt, isFolder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (item is not null) yield return item;
        }
    }

    /// <summary>A $I record read: null when it is not one (unknown version, cut short).</summary>
    public static (string Path, long Size, DateTime DeletedAt)? ParseInfo(byte[] b)
    {
        if (b.Length < 24) return null;
        var version = BitConverter.ToInt64(b, 0);
        var size = BitConverter.ToInt64(b, 8);
        var fileTime = BitConverter.ToInt64(b, 16);
        string path;
        if (version == 2)
        {
            if (b.Length < 28) return null;
            var chars = BitConverter.ToInt32(b, 24);
            if (chars <= 0 || 28L + chars * 2L > b.Length) return null;
            path = Encoding.Unicode.GetString(b, 28, chars * 2);
        }
        else if (version == 1)
        {
            if (b.Length < 24 + 2) return null;
            path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
        }
        else return null;
        var nul = path.IndexOf('\0');
        if (nul >= 0) path = path[..nul];
        if (path.Length == 0) return null;
        DateTime at;
        try { at = DateTime.FromFileTime(fileTime); }
        catch (ArgumentOutOfRangeException) { at = DateTime.MinValue; }
        return (path, size, at);
    }

    /// <summary>A version 2 record (as Windows 10+ writes it): for tests.</summary>
    public static byte[] MakeInfo(string path, long size, DateTime deletedAt)
    {
        var text = Encoding.Unicode.GetBytes(path + "\0");
        var b = new byte[28 + text.Length];
        BitConverter.GetBytes(2L).CopyTo(b, 0);
        BitConverter.GetBytes(size).CopyTo(b, 8);
        BitConverter.GetBytes(deletedAt.ToFileTime()).CopyTo(b, 16);
        BitConverter.GetBytes(path.Length + 1).CopyTo(b, 24);
        text.CopyTo(b, 28);
        return b;
    }

    /// <summary>Where a restored item goes: its old place, or « name (restauré).ext » (then « (restauré 2) »…) when
    /// something is there now.</summary>
    public static string RestoreTarget(string original, Func<string, bool> taken)
    {
        if (!taken(original)) return original;
        var dir = Path.GetDirectoryName(original) ?? "";
        var ext = Path.GetExtension(original);
        var stem = Path.GetFileNameWithoutExtension(original);
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(dir, $"{stem} (restauré{(n == 1 ? "" : " " + n)}){ext}");
            if (!taken(candidate)) return candidate;
        }
    }

    /// <summary>Puts the item back where it was (its folder made again if needed); returns where it went.</summary>
    public static string Restore(RecycleBinItem item)
    {
        var target = RestoreTarget(item.OriginalPath, p => File.Exists(p) || Directory.Exists(p));
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (item.IsFolder) MoveFolder(item.DataPath, target);
        else File.Move(item.DataPath, target);
        try { File.Delete(item.InfoPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return target;
    }

    /// <summary>Removes the item for good: its content and its record. Cannot be undone.</summary>
    public static void DeleteForGood(RecycleBinItem item)
    {
        if (item.IsFolder) { if (Directory.Exists(item.DataPath)) Directory.Delete(item.DataPath, recursive: true); }
        else if (File.Exists(item.DataPath))
        {
            File.SetAttributes(item.DataPath, FileAttributes.Normal); // a read-only file deleted to the bin stays read-only
            File.Delete(item.DataPath);
        }
        File.Delete(item.InfoPath);
    }

    // Directory.Move works within a drive only; a bin is on the drive of what it holds, but the original folder's
    // drive letter may have changed since.
    private static void MoveFolder(string from, string to)
    {
        if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) { Directory.Move(from, to); return; }
        CopyFolder(from, to);
        Directory.Delete(from, recursive: true);
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
