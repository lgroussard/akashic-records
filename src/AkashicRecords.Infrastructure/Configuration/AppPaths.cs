using System.Security.Cryptography;
using System.Text;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.Infrastructure.Configuration;

/// <summary>
/// The data root of this run, chosen once at startup before anything reads or writes user data.
/// <para>Default: the exe folder, with its usual layout (data\akashic.db, media\…, config\…, cache\…, music\…).</para>
/// <para>Profile slot: a keyed storage root under &lt;exe&gt;\compute\models\.cache\&lt;slotId&gt;\, holding the database as
/// "d" (SQLCipher) and every other file under a keyed name: the path it would have in the default layout
/// ("media\covers\x.jpg", "config\config.json", forward or back slashes) is mapped by <see cref="File"/> to
/// &lt;slot&gt;\&lt;hh&gt;\&lt;62 hex&gt; where the 64 hex = lowercase hex of HMAC-SHA256(nameKey, UTF-8(p)) and p is the path with '/'
/// separators, no leading '/', in lowercase invariant. The content of those files is in the SlotFile format.</para>
/// Tools (tools\yt-dlp.exe…) always stay in the exe folder.
/// </summary>
public static class AppPaths
{
    private static ProfileSlotKey? _slot;

    /// <summary>The exe folder.</summary>
    public static string Base => AppContext.BaseDirectory;

    /// <summary>Where this run's data lives: the exe folder, or the slot folder.</summary>
    public static string Root => _slot is null ? Base : SlotFolder(_slot.SlotId);

    public static bool InSlot => _slot is not null;

    /// <summary>The slot's keys (null outside a slot).</summary>
    public static ProfileSlotKey? Slot => _slot;

    /// <summary>Parent of every slot folder.</summary>
    public static string SlotsFolder => Path.Combine(Base, "compute", "models", ".cache");

    public static string SlotFolder(string slotId) => Path.Combine(SlotsFolder, slotId);

    public static string SlotDatabase(string slotId) => Path.Combine(SlotFolder(slotId), "d");

    /// <summary>A slot exists once its folder holds its database.</summary>
    public static bool SlotExists(ProfileSlotKey key) => System.IO.File.Exists(SlotDatabase(key.SlotId));

    /// <summary>Switches this run to the slot's data root. Only once, at startup, before any data is touched.</summary>
    public static void EnterSlot(ProfileSlotKey key)
    {
        if (_slot is not null) throw new InvalidOperationException("data root already chosen");
        _slot = key;
        Directory.CreateDirectory(SlotFolder(key.SlotId));
    }

    /// <summary>The database file of this run.</summary>
    public static string DatabasePath => _slot is null ? Path.Combine(Base, "data", "akashic.db") : SlotDatabase(_slot.SlotId);

    /// <summary>
    /// The full path of a data file given by its path relative to the default layout (as stored in the database).
    /// Default mode: Path.Combine(exe folder, relative), exactly as before. An absolute path is returned unchanged.
    /// </summary>
    public static string File(string relative)
    {
        if (_slot is null) return Path.Combine(Base, relative);
        if (Path.IsPathRooted(relative)) return relative;
        var name = KeyedName(_slot.NameKey, relative);
        return Path.Combine(SlotFolder(_slot.SlotId), name[..2], name[2..]);
    }

    /// <summary>A data folder (default layout name, e.g. "music"): a real folder with real names inside it.</summary>
    public static string Folder(string relative) => File(relative);

    /// <summary>64 lowercase hex: HMAC-SHA256(nameKey, normalised relative path).</summary>
    public static string KeyedName(byte[] nameKey, string relative)
    {
        var p = relative.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        return Convert.ToHexString(HMACSHA256.HashData(nameKey, Encoding.UTF8.GetBytes(p))).ToLowerInvariant();
    }
}
