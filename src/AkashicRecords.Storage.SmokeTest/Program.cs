using System.Security.Cryptography;
using System.Text;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;
using Microsoft.Data.Sqlite;

// Keyed storage of a profile slot, end to end, in this program's own output folder (never the app's):
// default-mode database on e_sqlite3, then the switch to a slot: SQLCipher database, keyed media files,
// keyed settings, keyed names. Prints test vectors for other implementations.

var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
    if (!ok) failures++;
}
bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

var baseDir = AppPaths.Base;
var marker = "plaintext-marker-" + Guid.NewGuid().ToString("N");
var markerBytes = Encoding.UTF8.GetBytes(marker);

// ---- Key derivation: fixed vectors ----
var vector = ProfileSlotKey.Derive("correct horse battery staple");
Console.WriteLine("vector passphrase : correct horse battery staple");
Console.WriteLine("vector master     : " + Convert.ToHexString(vector.Master).ToLowerInvariant());
Console.WriteLine("vector dbKey      : " + vector.DbKeyHex);
Console.WriteLine("vector fileKey    : " + Convert.ToHexString(vector.FileKey).ToLowerInvariant());
Console.WriteLine("vector nameKey    : " + Convert.ToHexString(vector.NameKey).ToLowerInvariant());
Console.WriteLine("vector slotId     : " + vector.SlotId);
Console.WriteLine("vector name(media\\covers\\a.jpg) : " + AppPaths.KeyedName(vector.NameKey, @"media\covers\a.jpg"));
Check(vector.SlotId.Length == 24, "slot id is 24 hex");
Check(ProfileSlotKey.FromMaster(vector.Master).DbKeyHex == vector.DbKeyHex, "keys re-expand from the master");
Check(ProfileSlotKey.Derive("correct horse battery stapl").SlotId != vector.SlotId, "another passphrase, another slot");
Check(AppPaths.KeyedName(vector.NameKey, @"Media\Covers\A.jpg") == AppPaths.KeyedName(vector.NameKey, "media/covers/a.jpg"), "names ignore case and separator");

// ---- SlotFile format ----
var fileKey = RandomNumberGenerator.GetBytes(32);
var scratch = Path.Combine(baseDir, "scratch");
Directory.CreateDirectory(scratch);
foreach (var size in new[] { 0, 1, SlotFile.DefaultChunkSize - 1, SlotFile.DefaultChunkSize, SlotFile.DefaultChunkSize + 1, 200_000 })
{
    var plain = RandomNumberGenerator.GetBytes(size);
    var path = Path.Combine(scratch, "f" + size);
    SlotFile.WriteAllBytes(path, plain, fileKey);
    var chunks = (size + SlotFile.DefaultChunkSize - 1) / SlotFile.DefaultChunkSize;
    Check(new FileInfo(path).Length == SlotFile.HeaderSize + size + chunks * SlotFile.TagSize, $"slot file {size} B: size on disk");
    Check(SlotFile.ReadAllBytes(path, fileKey).AsSpan().SequenceEqual(plain), $"slot file {size} B: round trip");
}
{
    var plain = RandomNumberGenerator.GetBytes(200_000);
    var path = Path.Combine(scratch, "seek");
    SlotFile.WriteAllBytes(path, plain, fileKey);
    using (var s = SlotFile.OpenRead(path, fileKey))
    {
        s.Position = 130_000;
        var part = new byte[10_000];
        s.ReadExactly(part);
        Check(part.AsSpan().SequenceEqual(plain.AsSpan(130_000, 10_000)), "slot file: seek across chunks");
    }
    var bytes = File.ReadAllBytes(path);
    bytes[SlotFile.HeaderSize + 70_000] ^= 1;
    File.WriteAllBytes(path, bytes);
    Check(Throws<CryptographicException>(() => SlotFile.ReadAllBytes(path, fileKey)), "slot file: a changed byte is refused");
    File.WriteAllBytes(path, bytes[..^5]);
    Check(Throws<CryptographicException>(() => SlotFile.ReadAllBytes(path, fileKey)), "slot file: a cut file is refused");
    SlotFile.WriteAllBytes(path, plain, fileKey);
    Check(Throws<CryptographicException>(() => SlotFile.ReadAllBytes(path, RandomNumberGenerator.GetBytes(32))), "slot file: another key is refused");
}

// ---- Default mode: plain database on e_sqlite3 ----
var defaultDb = Path.Combine(baseDir, "data", "akashic.db");
if (File.Exists(defaultDb)) File.Delete(defaultDb);
using (var c = new SqliteConnectionFactory().CreateOpenConnection())
{
    Check(Scalar(c, "PRAGMA cipher_version;") is null, "default mode: plain SQLite engine (no cipher_version)");
    Exec(c, "CREATE TABLE probe (v TEXT); INSERT INTO probe VALUES ($v);", marker);
}
SqliteConnection.ClearAllPools();
Check(Contains(File.ReadAllBytes(defaultDb), markerBytes), "default mode: database file is plain, as before");
Check(AppPaths.DatabasePath == defaultDb && MediaStorage.ResolveFullPath(@"media\covers\a.jpg") == Path.Combine(baseDir, @"media\covers\a.jpg"),
    "default mode: paths as before");

// ---- Slot mode ----
var key = ProfileSlotKey.Derive("smoke " + Guid.NewGuid());
var slotFolder = AppPaths.SlotFolder(key.SlotId);
Check(!AppPaths.SlotExists(key), "new slot does not exist yet");
AppPaths.EnterSlot(key);
KeyedSqlite.UseKeyedProvider();
SyncDatabase.RawKeyHex = key.DbKeyHex;
Check(slotFolder.StartsWith(Path.Combine(baseDir, "compute", "models", ".cache")), "slot folder under compute\\models\\.cache");

new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
Check(AppPaths.SlotExists(key), "slot exists once its database is created");
using (var c = new SqliteConnectionFactory().CreateOpenConnection())
{
    Check(Scalar(c, "PRAGMA cipher_version;") is string v && v.Length > 0, "slot: SQLCipher engine (" + Scalar(c, "PRAGMA cipher_version;") + ")");
    Exec(c, "CREATE TABLE probe (v TEXT); INSERT INTO probe VALUES ($v);", marker);
}
FileSync.EnsureSchema(AppPaths.DatabasePath); // the sync library's own connections, keyed
var dbBytes = File.ReadAllBytes(AppPaths.DatabasePath);
Check(!Contains(dbBytes, markerBytes), "slot: database file holds no plaintext");
Check(!Contains(dbBytes, "SQLite format 3"u8.ToArray()), "slot: database file has no SQLite header");
Check(Throws<SqliteException>(() =>
{
    using var c = new SqliteConnection(KeyedSqlite.ConnectionString(AppPaths.DatabasePath));
    c.Open();
    Scalar(c, "SELECT count(*) FROM sqlite_master;");
}), "slot: database unreadable without the key");
Check(Throws<SqliteException>(() =>
{
    using var c = KeyedSqlite.Open(AppPaths.DatabasePath, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
    Scalar(c, "SELECT count(*) FROM sqlite_master;");
}), "slot: database unreadable with another key");
using (var c = KeyedSqlite.Open(AppPaths.DatabasePath, key.DbKeyHex))
    Check(Scalar(c, "SELECT v FROM probe;") as string == marker, "slot: database readable with the key");
using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = defaultDb, Pooling = false }.ToString()))
{
    c.Open();
    Check(Scalar(c, "SELECT v FROM probe;") as string == marker, "slot engine still reads the plain default database (never asked to)");
}

// Media
var picked = Path.Combine(scratch, "picked.jpg");
var pictureBytes = RandomNumberGenerator.GetBytes(150_000).Concat(markerBytes).ToArray();
File.WriteAllBytes(picked, pictureBytes);
var relative = new MediaStorage().ImportCover(picked);
var stored = MediaStorage.ResolveFullPath(relative);
Check(relative.StartsWith(@"media\covers\") && relative.EndsWith(".jpg"), "slot: the database keeps the usual relative path");
Check(stored.StartsWith(slotFolder) && !Path.GetFileName(stored).Contains('.') && !stored.Contains("media"), "slot: stored under a keyed name");
Check(!Contains(File.ReadAllBytes(stored), markerBytes), "slot: media file on disk holds no plaintext");
Check(MediaStorage.ReadAllBytes(relative).AsSpan().SequenceEqual(pictureBytes), "slot: media reads back decrypted");
Check(MediaStorage.DisplayName(stored) == Path.GetFileName(relative), "slot: display name from the stored path");
Check(MediaStorage.ListStored(@"media\covers\", "").Contains(relative), "slot: listed in the stored index");
var copy = Path.Combine(scratch, "copy.jpg");
DataFiles.CopyOut(stored, copy);
Check(File.ReadAllBytes(copy).AsSpan().SequenceEqual(pictureBytes), "slot: save-as writes a readable copy where asked");
MediaStorage.DeleteFile(relative);
Check(!File.Exists(stored) && !MediaStorage.ListStored(@"media\covers\", "").Contains(relative), "slot: delete removes file and entry");
var fromBytes = new MediaStorage().ImportCoverFromBytes(markerBytes, ".png");
Check(!Contains(File.ReadAllBytes(MediaStorage.ResolveFullPath(fromBytes)), markerBytes), "slot: web cover holds no plaintext");

// Settings
var config = new ConfigService();
var settings = config.Load();
settings.TmdbApiKey = marker;
config.Save(settings);
config.Save(settings); // second save: replace with backup
Check(new ConfigService().Load().TmdbApiKey == marker, "slot: settings read back");
Check(!File.Exists(Path.Combine(baseDir, "config", "config.json")), "slot: no default config written");

// Nothing telling in the slot folder
SqliteConnection.ClearAllPools();
var names = Directory.EnumerateFileSystemEntries(slotFolder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(slotFolder, p)).ToList();
Console.WriteLine("slot folder: " + string.Join(", ", names));
Check(names.All(n => !n.Contains('.')), "slot folder: no extension, no readable name");
var everything = names.Select(n => Path.Combine(slotFolder, n)).Where(File.Exists).Select(File.ReadAllBytes);
Check(everything.All(b => !Contains(b, markerBytes)), "slot folder: no plaintext anywhere");

// Clean up this program's own test data.
try { Directory.Delete(slotFolder, true); Directory.Delete(scratch, true); File.Delete(defaultDb); } catch (IOException) { }

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;

static bool Throws<T>(Action action) where T : Exception
{
    try { action(); return false; }
    catch (T) { return true; }
}

static object? Scalar(SqliteConnection c, string sql)
{
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    var r = cmd.ExecuteScalar();
    return r is DBNull ? null : r;
}

static void Exec(SqliteConnection c, string sql, string value)
{
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    cmd.Parameters.AddWithValue("$v", value);
    cmd.ExecuteNonQuery();
}
