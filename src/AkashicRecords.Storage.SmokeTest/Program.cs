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

// ---- Intake: photos and journal entries carried from a default root into the slot ----
var normalRoot = Path.Combine(Path.GetTempPath(), "akashic-intake-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(normalRoot, "data"));
Directory.CreateDirectory(Path.Combine(normalRoot, "media", "archive"));
Directory.CreateDirectory(Path.Combine(normalRoot, "media", "photos"));
var normalDb = Path.Combine(normalRoot, "data", "akashic.db");
var photoA = Encoding.UTF8.GetBytes("original-a " + marker);
var photoAEdit = Encoding.UTF8.GetBytes("edited-a " + marker);
var photoKeep = Encoding.UTF8.GetBytes("other photo");
var journalPic = Encoding.UTF8.GetBytes("journal-photo " + marker);
File.WriteAllBytes(Path.Combine(normalRoot, @"media\archive\a.jpg"), photoA);
File.WriteAllBytes(Path.Combine(normalRoot, @"media\archive\a.jpg.edit-1a2b3c4d.jpg"), photoAEdit);
File.WriteAllBytes(Path.Combine(normalRoot, @"media\archive\k.jpg"), photoKeep);
File.WriteAllBytes(Path.Combine(normalRoot, @"media\photos\j.jpg"), journalPic);
string H(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
using (var n = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = normalDb, Pooling = false }.ToString()))
{
    n.Open();
    Run(n, $"""
        CREATE TABLE PhotoAlbum (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL);
        CREATE TABLE Photo (Id INTEGER PRIMARY KEY AUTOINCREMENT, ImagePath TEXT NOT NULL, Title TEXT NOT NULL DEFAULT '', Description TEXT NOT NULL DEFAULT '',
            TakenDate TEXT, Tags TEXT NOT NULL DEFAULT '', IsFavorite INTEGER NOT NULL DEFAULT 0, AlbumId INTEGER, ImportedAt TEXT NOT NULL);
        CREATE TABLE Observation (Id INTEGER PRIMARY KEY AUTOINCREMENT, ArtworkId INTEGER NOT NULL DEFAULT 0, Subject TEXT NOT NULL, Content TEXT NOT NULL,
            CreatedAt TEXT NOT NULL, OwnerKind TEXT NOT NULL DEFAULT 'Artwork', OwnerId INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Reference (Id INTEGER PRIMARY KEY AUTOINCREMENT, ObservationId INTEGER NOT NULL, ProjectId INTEGER NOT NULL);
        CREATE TABLE CalendarEventLink (Id INTEGER PRIMARY KEY AUTOINCREMENT, OwnerType TEXT NOT NULL DEFAULT 'Event', OwnerId INTEGER NOT NULL, Kind TEXT NOT NULL,
            Section TEXT NOT NULL, Title TEXT NOT NULL, PrimaryId INTEGER NOT NULL, SecondaryId INTEGER, Category INTEGER);
        CREATE TABLE JournalEntry (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Text TEXT NOT NULL, EntryDate TEXT NOT NULL, Tags TEXT NOT NULL);
        CREATE TABLE JournalPhoto (Id INTEGER PRIMARY KEY AUTOINCREMENT, EntryId INTEGER NOT NULL, ImagePath TEXT NOT NULL);
        CREATE TABLE sync_map (entity_type TEXT NOT NULL, sync_id TEXT NOT NULL, local_id INTEGER, rev INTEGER NOT NULL, synced_hash TEXT, deleted INTEGER NOT NULL DEFAULT 0,
            synced_values TEXT, alias INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(entity_type, sync_id));
        CREATE TABLE sync_file (Id INTEGER PRIMARY KEY AUTOINCREMENT, Path TEXT NOT NULL UNIQUE, Hash TEXT NOT NULL, Size INTEGER NOT NULL);
        CREATE TABLE sync_file_local (path TEXT PRIMARY KEY, size INTEGER NOT NULL, modified INTEGER NOT NULL, hash TEXT NOT NULL, uploaded INTEGER NOT NULL DEFAULT 0);
        INSERT INTO PhotoAlbum (Name, CreatedAt) VALUES ('Été', '2026-01-01T00:00:00');
        INSERT INTO Photo (ImagePath, Title, Description, TakenDate, Tags, IsFavorite, AlbumId, ImportedAt)
            VALUES ('media\archive\a.jpg.edit-1a2b3c4d.jpg', 'Plage {marker}', 'desc', '2026-07-14T10:00:00', 'mer', 1, 1, '2026-07-15T00:00:00');
        INSERT INTO Photo (ImagePath, Title, ImportedAt) VALUES ('media\archive\k.jpg', 'Autre', '2026-07-16T00:00:00');
        INSERT INTO Observation (Subject, Content, CreatedAt, OwnerKind, OwnerId) VALUES ('Lumière', 'note {marker}', '2026-07-15', 'Photo', 1);
        INSERT INTO Observation (Subject, Content, CreatedAt, OwnerKind, OwnerId) VALUES ('Autre', 'reste', '2026-07-16', 'Photo', 2);
        INSERT INTO Reference (ObservationId, ProjectId) VALUES (1, 9);
        INSERT INTO CalendarEventLink (OwnerId, Kind, Section, Title, PrimaryId) VALUES (5, 'Photo', 'Archives', 'Plage {marker}', 1);
        INSERT INTO JournalEntry (Title, Text, EntryDate, Tags) VALUES ('Jour', 'Première ligne {marker}
        suite', '2026-11-20T00:00:00', 'a');
        INSERT INTO JournalEntry (Title, Text, EntryDate, Tags) VALUES ('Garde', 'reste ici', '2026-11-21T00:00:00', '');
        INSERT INTO JournalPhoto (EntryId, ImagePath) VALUES (1, 'media\photos\j.jpg');
        INSERT INTO Observation (Subject, Content, CreatedAt, OwnerKind, OwnerId) VALUES ('Entrée', 'obs {marker}', '2026-11-20', 'JournalEntry', 1);
        INSERT INTO sync_map VALUES ('Photo', 'sp1', 1, 3, 'h', 0, '{"{"}"Title":"Plage {marker}"{"}"}', 0);
        INSERT INTO sync_map VALUES ('Observation', 'so1', 1, 1, 'h', 0, '{"{"}{"}"}', 0);
        INSERT INTO sync_map VALUES ('Reference', 'sr1', 1, 1, 'h', 0, '{"{"}{"}"}', 0);
        INSERT INTO sync_map VALUES ('CalendarEventLink', 'sl1', 1, 1, 'h', 0, '{"{"}{"}"}', 0);
        INSERT INTO sync_map VALUES ('Photo', 'sp2', 2, 1, 'h', 0, '{"{"}{"}"}', 0);
        INSERT INTO sync_map VALUES ('JournalEntry', 'sj1', 1, 1, 'h', 0, '{"{"}{"}"}', 0);
        INSERT INTO sync_map VALUES ('JournalPhoto', 'sjp1', 1, 1, 'h', 0, '{"{"}{"}"}', 0);
        INSERT INTO sync_map VALUES ('MediaFile', 'sfa', 1, 1, 'h', 0, '{"{"}"Path":"media/archive/a.jpg"{"}"}', 0);
        INSERT INTO sync_file (Path, Hash, Size) VALUES ('media/archive/a.jpg', '{H(photoA)}', 1);
        INSERT INTO sync_file (Path, Hash, Size) VALUES ('media/archive/a.jpg.edit-1a2b3c4d.jpg', '{H(photoAEdit)}', 1);
        INSERT INTO sync_file (Path, Hash, Size) VALUES ('media/archive/k.jpg', '{H(photoKeep)}', 1);
        INSERT INTO sync_file_local VALUES ('media/photos/j.jpg', 1, 1, '{H(journalPic)}', 1);
        """);
}
var normalFilesBefore = Directory.EnumerateFiles(normalRoot, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase);
var intake = new SlotIntake(normalRoot);
Check(intake.Available && intake.Albums().Single().Name == "Été" && intake.Photos().Count == 2
      && intake.Entries().Single(e => e.Title == "Jour") is { Photos: 1 } jour && jour.FirstLine.StartsWith("Première ligne"),
    "intake: the default root's albums, photos and entries are listed from the slot process");
Check(intake.ReadNormalFile(@"media\archive\k.jpg")!.AsSpan().SequenceEqual(photoKeep) && intake.ReadNormalFile(@"..\x") is null,
    "intake: default-root pictures read in memory; no path outside it");

var sentToHub = new List<SlotIntake.PurgeItem>();
SlotIntake.PurgeSender hubUp = (items, _) => { sentToHub.AddRange(items); return Task.CompletedTask; };
SlotIntake.PurgeSender hubDown = (_, _) => throw new HttpRequestException("unreachable");
var photoMove = intake.MovePhotosAsync([1], hubUp).GetAwaiter().GetResult();
Check(photoMove.Moved == 1 && photoMove.Failed.Count == 0 && photoMove.HubDone && photoMove.HubPending == 0, "intake: one photo moved, hub told");
using (var c = new SqliteConnectionFactory().CreateOpenConnection())
{
    using var cmd = c.CreateCommand();
    cmd.CommandText = "SELECT p.ImagePath, p.Title, p.Description, p.TakenDate, p.Tags, p.IsFavorite, a.Name, p.ImportedAt, p.Id FROM Photo p LEFT JOIN PhotoAlbum a ON a.Id = p.AlbumId WHERE p.Title LIKE 'Plage%'";
    using var r = cmd.ExecuteReader();
    Check(r.Read() && r.GetString(1) == "Plage " + marker && r.GetString(2) == "desc" && r.GetString(3) == "2026-07-14T10:00:00" && r.GetString(4) == "mer"
          && r.GetInt64(5) == 1 && r.GetString(6) == "Été" && r.GetString(7) == "2026-07-15T00:00:00",
        "intake: the photo row is in the slot (title, description, date, tags, favourite, imported-at, album by name)");
    var slotPath = r.GetString(0);
    var slotId = r.GetInt64(8);
    var slotFile = MediaStorage.ResolveFullPath(slotPath);
    Check(slotPath.StartsWith(@"media\archive\") && slotPath.EndsWith(".jpg") && !slotPath.Contains(".edit-")
          && MediaStorage.ReadAllBytes(slotPath).AsSpan().SequenceEqual(photoAEdit) && !Contains(File.ReadAllBytes(slotFile), markerBytes),
        "intake: the picture shown (the edit) is in the slot, keyed and readable");
    Check(Scalar(c, $"SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'Photo' AND OwnerId = {slotId} AND Content = 'note {marker}'") is 1L,
        "intake: its observation came along");
}
using (var n = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = normalDb, Pooling = false }.ToString()))
{
    n.Open();
    Check(Scalar(n, "SELECT COUNT(*) FROM Photo WHERE Id = 1") is 0L && Scalar(n, "SELECT COUNT(*) FROM Photo WHERE Id = 2") is 1L
          && Scalar(n, "SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'Photo'") is 1L && Scalar(n, "SELECT COUNT(*) FROM Reference") is 0L
          && Scalar(n, "SELECT COUNT(*) FROM CalendarEventLink") is 0L,
        "intake: gone from the default database with its observation, reference and calendar link; the other photo stays");
    Check(Scalar(n, "SELECT COUNT(*) FROM sync_file WHERE Path LIKE 'media/archive/a.jpg%'") is 0L && Scalar(n, "SELECT COUNT(*) FROM sync_file") is 1L
          && Scalar(n, "SELECT COUNT(*) FROM sync_map WHERE synced_values LIKE '%" + marker + "%'") is 0L && Scalar(n, "SELECT COUNT(*) FROM sync_map") is 8L,
        "intake: its file listings go, the sync map keeps ids (to receive the deletion) but no values");
}
Check(!File.Exists(Path.Combine(normalRoot, @"media\archive\a.jpg")) && !File.Exists(Path.Combine(normalRoot, @"media\archive\a.jpg.edit-1a2b3c4d.jpg"))
      && File.Exists(Path.Combine(normalRoot, @"media\archive\k.jpg")),
    "intake: the picture and its versions are deleted from the default root; the other photo's file stays");
Check(sentToHub.Contains(new("Photo", "sp1", null)) && sentToHub.Contains(new("Observation", "so1", null)) && sentToHub.Contains(new("Reference", "sr1", null))
      && sentToHub.Contains(new("CalendarEventLink", "sl1", null)) && sentToHub.Contains(new(null, null, H(photoA))) && sentToHub.Contains(new(null, null, H(photoAEdit)))
      && sentToHub.Count == 6,
    "intake: the hub is asked to remove the rows (sync ids) and the contents (hashes), nothing else");

sentToHub.Clear();
var entryMove = intake.MoveEntriesAsync([1], hubDown).GetAwaiter().GetResult();
Check(entryMove.Moved == 1 && !entryMove.HubDone && entryMove.HubPending == 3, "intake: one journal entry moved; hub unreachable, request kept");
using (var c = new SqliteConnectionFactory().CreateOpenConnection())
{
    var entryId = Scalar(c, "SELECT Id FROM JournalEntry WHERE Title = 'Jour'") as long?;
    var jp = Scalar(c, $"SELECT ImagePath FROM JournalPhoto WHERE EntryId = {entryId}") as string;
    Check(entryId is not null && (Scalar(c, $"SELECT Text FROM JournalEntry WHERE Id = {entryId}") as string)!.Contains(marker)
          && jp is not null && jp.StartsWith(@"media\photos\") && MediaStorage.ReadAllBytes(jp).AsSpan().SequenceEqual(journalPic)
          && Scalar(c, $"SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'JournalEntry' AND OwnerId = {entryId}") is 1L,
        "intake: the entry is in the slot with its photo (keyed, readable) and its observation");
    using var cols = c.CreateCommand();
    cols.CommandText = "SELECT group_concat(name) FROM pragma_table_info('intake_pending')";
    Check(cols.ExecuteScalar() as string == "id,entity,sync_id,hash" && Scalar(c, "SELECT COUNT(*) FROM intake_pending") is 3L,
        "intake: the pending request holds entity, sync id and hash only, in the slot database");
}
using (var n = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = normalDb, Pooling = false }.ToString()))
{
    n.Open();
    Check(Scalar(n, "SELECT COUNT(*) FROM JournalEntry") is 1L && Scalar(n, "SELECT COUNT(*) FROM JournalPhoto") is 0L
          && Scalar(n, "SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'JournalEntry'") is 0L && Scalar(n, "SELECT COUNT(*) FROM sync_file_local") is 0L,
        "intake: the entry, its photo, its observation and its file record are gone from the default database");
}
Check(!File.Exists(Path.Combine(normalRoot, @"media\photos\j.jpg")), "intake: the entry's picture is deleted from the default root");
Check(SlotIntake.RetryPendingAsync(hubDown).GetAwaiter().GetResult() == 3 && SlotIntake.RetryPendingAsync(hubUp).GetAwaiter().GetResult() == 0
      && sentToHub.Contains(new("JournalEntry", "sj1", null)) && sentToHub.Contains(new("JournalPhoto", "sjp1", null)) && sentToHub.Contains(new(null, null, H(journalPic))),
    "intake: the kept request is sent at the next try, then forgotten");
SqliteConnection.ClearAllPools();
var normalFilesAfter = Directory.EnumerateFiles(normalRoot, "*", SearchOption.AllDirectories).ToList();
Check(normalFilesAfter.All(normalFilesBefore.Contains), "intake: nothing new written under the default root (only deletions)");
Check(!Contains(File.ReadAllBytes(normalDb), markerBytes),
    "intake: nothing of the moved items left readable in the default database file (deleted content overwritten)");
try { Directory.Delete(normalRoot, true); } catch (IOException) { }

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

static void Run(SqliteConnection c, string sql)
{
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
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
