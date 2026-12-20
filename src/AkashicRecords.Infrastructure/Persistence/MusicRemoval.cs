using System.Runtime.InteropServices;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// « Supprimer partout »: a track leaves the catalogue of every device. Here its row goes (the delete travels with the
/// sync) and its file goes to the Windows recycle bin; a device that receives the delete removes its own copy
/// (SyncReport.RemovedMusic). The hub keeps the audio 30 days once no device lists it, then removes it (BlobCleaner).
/// A file that cannot go now (being played, locked) is remembered in `music_removed`: the scan does not list it again
/// and tries again. The phone does the same (music/MusicRemoval.kt).
/// </summary>
public sealed class MusicRemoval(SqliteConnectionFactory factory)
{
    public void DeleteEverywhere(MusicTrack track)
    {
        new MusicTrackRepository(factory).Delete(track.Id);
        RemoveFile(track.FilePath);
    }

    /// <summary>This device's copy of a deleted track: to the recycle bin, or remembered until it can go.</summary>
    public void RemoveFile(string filePath)
    {
        if (Configuration.AppPaths.InSlot || string.IsNullOrWhiteSpace(filePath)) return;
        var full = FullPath(filePath);
        if (!File.Exists(full)) return;
        if (!ToRecycleBin(full) && File.Exists(full)) Exec("INSERT OR IGNORE INTO music_removed(path) VALUES ($p)", Key(filePath));
    }

    /// <summary>Paths ("music/…") the scan must leave out; their files are tried again first.</summary>
    public HashSet<string> Pending()
    {
        var left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS music_removed(path TEXT PRIMARY KEY); SELECT path FROM music_removed";
        var paths = new List<string>();
        using (var r = cmd.ExecuteReader()) while (r.Read()) paths.Add(r.GetString(0));
        foreach (var p in paths)
        {
            var full = FullPath(p);
            if (File.Exists(full) && !ToRecycleBin(full) && File.Exists(full)) left.Add(p);
            else Exec("DELETE FROM music_removed WHERE path = $p", p);
        }
        return left;
    }

    private static string Key(string filePath) => filePath.Replace('\\', '/');
    private static string FullPath(string filePath) => Path.Combine(AppContext.BaseDirectory, filePath.Replace('/', Path.DirectorySeparatorChar));

    private void Exec(string sql, string path)
    {
        using var c = factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS music_removed(path TEXT PRIMARY KEY); " + sql;
        cmd.Parameters.AddWithValue("$p", path);
        cmd.ExecuteNonQuery();
    }

    // ---- the Windows recycle bin (SHFileOperation with FOF_ALLOWUNDO): the user can still take a file back there.

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        public bool Aborted;
        public IntPtr Mappings;
        public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOp op);

    private static bool ToRecycleBin(string full)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        try
        {
            var op = new ShFileOp { Func = FO_DELETE, From = full + "\0\0", Flags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI };
            return SHFileOperation(ref op) == 0 && !op.Aborted;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }
}
