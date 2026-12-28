using System.Globalization;
using AkashicRecords.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>One item in the Akashic bin: its table and row, what it is, how to recognise it, when it was deleted.</summary>
public sealed record BinEntry(string Table, int Id, string Kind, string Title, string Detail, DateTime DeletedAt)
{
    /// <summary>When it goes for good (<see cref="AkashicBin.KeepDays"/> after it was deleted).</summary>
    public DateTime GoesAt => DeletedAt.AddDays(AkashicBin.KeepDays);
}

/// <summary>What the bin knows of one kind of item: its table, its French name, the SQL giving its title and a short
/// line under it.</summary>
public sealed record BinKind(string Table, string Kind, string TitleSql, string DetailSql);

/// <summary>
/// « Corbeille Akashic »: deleted items wait here 30 days before they are removed for good.
///
/// An item in the bin is its own row with `DeletedAt` set (the time it was deleted); every normal read of the app leaves
/// such rows out. Nothing else changes: its children (a journal entry's photos and observations, a project's tasks, a
/// transition's steps, an artwork's evaluations...) are not touched, nor its files, so restoring is emptying
/// `DeletedAt` again and everything comes back as it was. `DeletedAt` is a column like any other for the sync engine:
/// putting an item in the bin, or taking it out, travels to every device; an edit made elsewhere at the same time wins
/// over the bin (SyncEngine.KeepEditOutOfBin). Only <see cref="Purge"/> deletes rows and files - what the delete
/// buttons used to do at once - and that delete travels as a delete. The phone has the same bin (android
/// .../data/AkashicBin.kt): change both together.
///
/// In a profile slot the factory opens the slot's database: the slot has its own bin.
/// </summary>
public sealed class AkashicBin
{
    public const int KeepDays = 30;
    public const string Column = "DeletedAt";

    /// <summary>The kinds of items that go to the bin (the tables carrying `DeletedAt`). Same list on the phone.</summary>
    public static readonly IReadOnlyList<BinKind> Kinds =
    [
        new("JournalEntry", "Entrée de journal", "CASE WHEN trim(Title) <> '' THEN Title ELSE 'Journal du ' || substr(EntryDate, 1, 10) END", "substr(Text, 1, 120)"),
        new("QuickNote", "Note rapide", "Text", "''"),
        new("CalendarEvent", "Événement", "Title", "substr(Date, 1, 10)"),
        new("Birthday", "Anniversaire", "Name", "printf('%02d/%02d', Day, Month)"),
        new("Recipe", "Recette", "Title", "Category"),
        new("Recueil", "Recueil", "Title", "Summary"),
        new("Poem", "Poème", "Title", "substr(Text, 1, 120)"),
        new("Artwork", "Œuvre", "Title", "''"),
        new("WatchlistItem", "À voir", "Title", "''"),
        new("Photo", "Photo", "CASE WHEN trim(Title) <> '' THEN Title ELSE ImagePath END", "COALESCE(substr(TakenDate, 1, 10), substr(ImportedAt, 1, 10), '')"),
        // Since v15: an album goes to the bin with its photos (the same stamp); the bin lists it as one item.
        new("PhotoAlbum", "Album photo", "Name", "(SELECT COUNT(*) FROM Photo p WHERE p.AlbumId = PhotoAlbum.Id AND p.DeletedAt = PhotoAlbum.DeletedAt) || ' photo(s)'"),
        new("RefImage", "Image de référence", "CASE WHEN trim(Title) <> '' THEN Title ELSE ImagePath END", "Author"),
        new("PersonalProject", "Projet", "Title", "substr(Description, 1, 120)"),
        new("ProjectTask", "Tâche", "Text", "COALESCE((SELECT 'Projet « ' || p.Title || ' »' FROM PersonalProject p WHERE p.Id = ProjectId), '')"),
        new("Transition", "Transition", "Title", "substr(Description, 1, 120)"),
        new("TransitionStep", "Étape", "Text", "COALESCE((SELECT 'Transition « ' || t.Title || ' »' FROM \"Transition\" t WHERE t.Id = TransitionId), '')"),
        // Since v22 (phone Room v22). A highlight goes with its observation, a book with its highlights (the same stamp).
        new("Observation", "Observation", "CASE WHEN trim(Subject) <> '' THEN Subject ELSE Content END", "CASE WHEN trim(Subject) <> '' THEN substr(Content, 1, 120) ELSE '' END"),
        new("JournalPhoto", "Photo du journal", "COALESCE((SELECT CASE WHEN trim(e.Title) <> '' THEN e.Title ELSE 'Journal du ' || substr(e.EntryDate, 1, 10) END FROM JournalEntry e WHERE e.Id = EntryId), 'Photo du journal')", "''"),
        new("Book", "Livre", "Title", "Author"),
        new("BookHighlight", "Passage surligné", "Text", "COALESCE((SELECT 'Livre « ' || b.Title || ' »' FROM Book b WHERE b.Id = BookId), '')"),
        new("Ticket", "Billet", "Title", "substr(Date, 1, 10)"),
        // The learning games' words (LearnRepository, created with the column).
        new("LearnWord", "Mot", "Word", "substr(Definition, 1, 120)"),
        new("ArtisticProject", "Projet artistique", "Title", "(SELECT COUNT(*) FROM CanvasElement e WHERE e.ProjectId = ArtisticProject.Id) || ' élément(s) sur la toile'"),
        // Since Room v23: Collections' « Envies » lists (À lire, À jouer, À acheter) and Art › Inspirations.
        new("WishItem", "Envie", "Title", "CASE List WHEN 'Lire' THEN 'À lire' WHEN 'Jouer' THEN 'À jouer' ELSE 'À acheter' END"),
        new("Inspiration", "Inspiration", "CASE WHEN trim(Title) <> '' THEN Title ELSE substr(Body, 1, 80) END", "substr(Body, 1, 120)"),
        // Since Room v28: a sketch session of Références (its pictures stay in their boards).
        new("SketchSession", "Séance de croquis", "'Séance du ' || substr(CreatedAt, 9, 2) || '/' || substr(CreatedAt, 6, 2) || '/' || substr(CreatedAt, 1, 4)", "Boards"),
        // Since Room v30: a card of the address book (Calendrier › « Carnet »).
        new("Contact", "Adresse", "Name", "replace(Address, char(10), ', ')"),
    ];

    public static IEnumerable<string> Tables => Kinds.Select(k => k.Table);

    /// <summary>When this run of the app started (the purge waits for a sync made after it).</summary>
    public static readonly DateTime SessionStart = DateTime.Now;

    /// <summary>
    /// Whether <see cref="PurgeExpired"/> may run now. A device that was closed for weeks must not remove for good an
    /// item that another device restored meanwhile: when it is paired, it waits for its first successful sync of this
    /// run (the restore has arrived by then); never paired, it has no one to hear from and purges at once. Offline all
    /// along: nothing is purged (the items only wait longer). Same rule on the phone (AkashicBin.purgeAllowed).
    /// </summary>
    public static bool PurgeAllowed(bool paired, DateTime? lastSuccess, DateTime sessionStart) => !paired || lastSuccess >= sessionStart;

    /// <summary>The rows of a kind the bin shows on their own: a photo that went with its album (same stamp, album
    /// still in the bin) is shown, restored and removed with the album. Same filter on the phone.</summary>
    private static string Shown(string table) => table switch
    {
        "Photo" => " AND NOT EXISTS (SELECT 1 FROM PhotoAlbum a WHERE a.Id = Photo.AlbumId AND a.DeletedAt = Photo.DeletedAt)",
        // A highlight's observation, a book's highlights: shown, restored and removed with them (same stamp).
        "Observation" => " AND NOT EXISTS (SELECT 1 FROM BookHighlight h WHERE h.ObservationId = Observation.Id AND h.DeletedAt = Observation.DeletedAt)",
        "BookHighlight" => " AND NOT EXISTS (SELECT 1 FROM Book b WHERE b.Id = BookHighlight.BookId AND b.DeletedAt = BookHighlight.DeletedAt)",
        // A stage's tasks: with their stage.
        "ProjectTask" => " AND NOT EXISTS (SELECT 1 FROM ProjectTask s WHERE s.Id = ProjectTask.StageId AND s.DeletedAt = ProjectTask.DeletedAt)",
        _ => "",
    };

    public static BinKind KindOf(string table) => Kinds.FirstOrDefault(k => k.Table == table)
        ?? throw new ArgumentException($"« {table} » ne va pas dans la corbeille Akashic.", nameof(table));

    /// <summary>The value written in `DeletedAt`: local time, the same text form on the PC and the phone, so that the
    /// texts sort as the times do.</summary>
    public static string Stamp(DateTime when) => when.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private readonly SqliteConnectionFactory _factory;

    public AkashicBin(SqliteConnectionFactory factory) => _factory = factory;

    /// <summary>Puts an item in the bin. Its children and files stay as they are.</summary>
    public void Put(string table, int id, DateTime? now = null)
    {
        KindOf(table);
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        var at = Stamp(now ?? DateTime.Now);
        // An album takes its photos along, with the same stamp: restoring it brings back those, not the ones deleted before.
        if (table == "PhotoAlbum")
            Exec(c, tx, "UPDATE Photo SET DeletedAt = $at WHERE AlbumId = $id AND DeletedAt IS NULL AND EXISTS (SELECT 1 FROM PhotoAlbum WHERE Id = $id AND DeletedAt IS NULL)",
                ("$at", at), ("$id", id));
        // A book takes its highlights along; a highlight its observation (the one it mirrors in Collections).
        if (table == "Book")
            Exec(c, tx, "UPDATE BookHighlight SET DeletedAt = $at WHERE BookId = $id AND DeletedAt IS NULL AND EXISTS (SELECT 1 FROM Book WHERE Id = $id AND DeletedAt IS NULL)",
                ("$at", at), ("$id", id));
        if (table == "BookHighlight")
            Exec(c, tx, "UPDATE Observation SET DeletedAt = $at WHERE DeletedAt IS NULL AND Id = (SELECT ObservationId FROM BookHighlight WHERE Id = $id AND DeletedAt IS NULL)",
                ("$at", at), ("$id", id));
        // An event takes its tickets along (its departure reminder stops with it), as the hub does for a cancelled booking.
        if (table == "CalendarEvent")
            Exec(c, tx, "UPDATE Ticket SET DeletedAt = $at WHERE EventId = $id AND DeletedAt IS NULL AND EXISTS (SELECT 1 FROM CalendarEvent WHERE Id = $id AND DeletedAt IS NULL)",
                ("$at", at), ("$id", id));
        // A stage of a project takes its tasks along.
        if (table == "ProjectTask")
            Exec(c, tx, "UPDATE ProjectTask SET DeletedAt = $at WHERE StageId = $id AND DeletedAt IS NULL AND EXISTS (SELECT 1 FROM ProjectTask s WHERE s.Id = $id AND s.DeletedAt IS NULL)",
                ("$at", at), ("$id", id));
        Exec(c, tx, $"UPDATE \"{table}\" SET DeletedAt = $at WHERE Id = $id AND DeletedAt IS NULL", ("$at", at), ("$id", id));
        tx.Commit();
    }

    /// <summary>
    /// Takes an item out of the bin: it is back where it was, with its children and files. A task or a step comes back
    /// with its project or transition if that is in the bin too (or it would stay out of sight). Returns a sentence for
    /// the user when it could not be done (another entry already holds that day of the journal), null when done.
    /// </summary>
    public string? Restore(string table, int id)
    {
        KindOf(table);
        // A journal photo comes back with its entry when that is in the bin too (or it would stay out of sight).
        if (table == "JournalPhoto")
        {
            object? entry;
            using (var p = _factory.CreateOpenConnection())
                entry = Scalar(p, null, "SELECT e.Id FROM JournalPhoto p, JournalEntry e WHERE p.Id = $id AND e.Id = p.EntryId AND e.DeletedAt IS NOT NULL", ("$id", id));
            if (entry is long entryId && Restore("JournalEntry", (int)entryId) is { } why) return why;
        }
        // An observation comes back with its owner (a journal entry, a recipe, a photo...) when that is in the bin too
        // (or it would stay out of sight, then go for good with it).
        if (table == "Observation")
        {
            string? ownerKind = null;
            long ownerId = 0;
            using (var p = _factory.CreateOpenConnection())
            using (var cmd = Command(p, null, "SELECT OwnerKind, OwnerId FROM Observation WHERE Id = $id", ("$id", id)))
            using (var r = cmd.ExecuteReader())
                if (r.Read() && !r.IsDBNull(0) && !r.IsDBNull(1)) (ownerKind, ownerId) = (r.GetString(0), r.GetInt64(1));
            if (ownerKind is not null && Kinds.Any(k => k.Table == ownerKind))
            {
                bool binned;
                using (var p = _factory.CreateOpenConnection())
                    binned = Scalar(p, null, $"SELECT 1 FROM \"{ownerKind}\" WHERE Id = $o AND DeletedAt IS NOT NULL", ("$o", ownerId)) is not null;
                if (binned && Restore(ownerKind, (int)ownerId) is { } why) return why;
            }
        }
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        if (table == "JournalEntry"
            && Scalar(c, tx, """
                SELECT o.Id FROM JournalEntry o, JournalEntry b
                WHERE b.Id = $id AND o.Id <> b.Id AND o.DeletedAt IS NULL AND substr(o.EntryDate, 1, 10) = substr(b.EntryDate, 1, 10)
                """, ("$id", id)) is not null)
            return "Une autre entrée existe déjà pour ce jour-là dans le journal. Supprime-la d'abord (elle ira dans la corbeille), puis restaure celle-ci.";
        // An album: the photos that went with it (same stamp) come back too. A photo: its album too when that is in
        // the bin (or the photo would stay out of sight).
        if (table == "PhotoAlbum")
            Exec(c, tx, "UPDATE Photo SET DeletedAt = NULL WHERE AlbumId = $id AND DeletedAt = (SELECT DeletedAt FROM PhotoAlbum WHERE Id = $id)", ("$id", id));
        // An event: the tickets that went with it (same stamp) come back too.
        if (table == "CalendarEvent")
            Exec(c, tx, "UPDATE Ticket SET DeletedAt = NULL WHERE EventId = $id AND DeletedAt = (SELECT DeletedAt FROM CalendarEvent WHERE Id = $id)", ("$id", id));
        if (table == "Photo")
            Exec(c, tx, "UPDATE PhotoAlbum SET DeletedAt = NULL WHERE Id = (SELECT AlbumId FROM Photo WHERE Id = $id) AND DeletedAt IS NOT NULL", ("$id", id));
        // A book: the highlights that went with it come back. A highlight: its observation (same stamp), and its book
        // (with the highlights that went with that) when it is in the bin.
        if (table == "Book")
            Exec(c, tx, "UPDATE BookHighlight SET DeletedAt = NULL WHERE BookId = $id AND DeletedAt = (SELECT DeletedAt FROM Book WHERE Id = $id)", ("$id", id));
        if (table == "BookHighlight")
            Exec(c, tx, """
                UPDATE Observation SET DeletedAt = NULL WHERE Id = (SELECT ObservationId FROM BookHighlight WHERE Id = $id) AND DeletedAt = (SELECT DeletedAt FROM BookHighlight WHERE Id = $id);
                UPDATE BookHighlight SET DeletedAt = NULL WHERE BookId = (SELECT BookId FROM BookHighlight WHERE Id = $id)
                    AND DeletedAt = (SELECT b.DeletedAt FROM Book b, BookHighlight h WHERE h.Id = $id AND b.Id = h.BookId);
                UPDATE Book SET DeletedAt = NULL WHERE Id = (SELECT BookId FROM BookHighlight WHERE Id = $id) AND DeletedAt IS NOT NULL;
                """, ("$id", id));
        // A stage: the tasks that went with it come back. A task: its stage too.
        if (table == "ProjectTask")
            Exec(c, tx, """
                UPDATE ProjectTask SET DeletedAt = NULL WHERE StageId = $id AND DeletedAt = (SELECT DeletedAt FROM ProjectTask WHERE Id = $id);
                UPDATE ProjectTask SET DeletedAt = NULL WHERE Id = (SELECT StageId FROM ProjectTask WHERE Id = $id);
                """, ("$id", id));
        Exec(c, tx, $"UPDATE \"{table}\" SET DeletedAt = NULL WHERE Id = $id", ("$id", id));
        if (table == "ProjectTask")
            Exec(c, tx, "UPDATE PersonalProject SET DeletedAt = NULL WHERE Id = (SELECT ProjectId FROM ProjectTask WHERE Id = $id)", ("$id", id));
        if (table == "TransitionStep")
            Exec(c, tx, "UPDATE \"Transition\" SET DeletedAt = NULL WHERE Id = (SELECT TransitionId FROM TransitionStep WHERE Id = $id)", ("$id", id));
        tx.Commit();
        return null;
    }

    /// <summary>Everything in the bin, the latest deleted first.</summary>
    public IReadOnlyList<BinEntry> List()
    {
        using var c = _factory.CreateOpenConnection();
        var list = new List<BinEntry>();
        foreach (var k in Kinds)
        {
            if (!HasBinColumn(c, k.Table)) continue;
            using var cmd = Command(c, null,
                $"SELECT Id, DeletedAt, COALESCE({k.TitleSql}, ''), COALESCE({k.DetailSql}, '') FROM \"{k.Table}\" WHERE DeletedAt IS NOT NULL{Shown(k.Table)}");
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new BinEntry(k.Table, r.GetInt32(0), k.Kind, LongDay(Clean(r.GetString(2))), Clean(r.GetString(3)), ParseStamp(r.GetString(1))));
        }
        return list.OrderByDescending(e => e.DeletedAt).ThenBy(e => e.Kind).ToList();
    }

    // « Journal du 2026-11-26 » (an untitled entry) reads « Journal du 26 novembre 2026 ».
    private static string LongDay(string title) =>
        title.StartsWith("Journal du ", StringComparison.Ordinal) && DateTime.TryParseExact(title["Journal du ".Length..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? "Journal du " + day.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("fr-FR"))
            : title;

    public int Count()
    {
        using var c = _factory.CreateOpenConnection();
        var n = 0;
        foreach (var k in Kinds)
            if (HasBinColumn(c, k.Table) && Scalar(c, null, $"SELECT COUNT(*) FROM \"{k.Table}\" WHERE DeletedAt IS NOT NULL{Shown(k.Table)}") is long count)
                n += (int)count;
        return n;
    }

    /// <summary>Removes for good what has been in the bin for <see cref="KeepDays"/> days. Returns how many items went.</summary>
    public int PurgeExpired(DateTime? now = null)
    {
        var limit = Stamp((now ?? DateTime.Now).AddDays(-KeepDays));
        var gone = 0;
        using (var c = _factory.CreateOpenConnection())
        {
            var expired = new List<(string Table, int Id)>();
            foreach (var k in Kinds)
            {
                if (!HasBinColumn(c, k.Table)) continue;
                using var cmd = Command(c, null, $"SELECT Id FROM \"{k.Table}\" WHERE DeletedAt IS NOT NULL AND DeletedAt < $limit", ("$limit", limit));
                using var r = cmd.ExecuteReader();
                while (r.Read()) expired.Add((k.Table, r.GetInt32(0)));
            }
            c.Close();
            foreach (var (table, id) in expired) { Purge(table, id); gone++; }
        }
        return gone;
    }

    /// <summary>« Vider la corbeille »: everything in it removed for good. Returns how many items went.</summary>
    public int Empty()
    {
        var all = List();
        foreach (var e in all) Purge(e.Table, e.Id);
        return all.Count;
    }

    /// <summary>
    /// Removes an item for good, with what the delete buttons used to remove along with it: its children (photos of a
    /// journal entry, tasks of a project...), its observations, the calendar links to it, and its files. The deletes
    /// travel to every device. Only for an item in the bin: one in use is left alone.
    /// </summary>
    public void Purge(string table, int id)
    {
        KindOf(table);
        var files = new List<string>();
        // An album: first the photos that went to the bin with it (each removed as a photo is, files included).
        if (table == "PhotoAlbum")
        {
            List<string> withIt;
            using (var c = _factory.CreateOpenConnection())
                withIt = Strings(c, null, "SELECT CAST(p.Id AS TEXT) FROM Photo p, PhotoAlbum a WHERE a.Id = $id AND a.DeletedAt IS NOT NULL AND p.AlbumId = a.Id AND p.DeletedAt = a.DeletedAt", ("$id", id));
            foreach (var photo in withIt) Purge("Photo", int.Parse(photo, CultureInfo.InvariantCulture));
        }
        // A book: first its highlights in the bin (each with the observation that went with it). A highlight: first the
        // observation that went to the bin with it (same stamp).
        if (table == "Book")
        {
            List<string> highlights;
            using (var c = _factory.CreateOpenConnection())
                highlights = Strings(c, null, "SELECT CAST(h.Id AS TEXT) FROM BookHighlight h, Book b WHERE b.Id = $id AND b.DeletedAt IS NOT NULL AND h.BookId = b.Id AND h.DeletedAt IS NOT NULL", ("$id", id));
            foreach (var h in highlights) Purge("BookHighlight", int.Parse(h, CultureInfo.InvariantCulture));
        }
        if (table == "BookHighlight")
        {
            List<string> withIt;
            using (var c = _factory.CreateOpenConnection())
                withIt = Strings(c, null, "SELECT CAST(o.Id AS TEXT) FROM BookHighlight h, Observation o WHERE h.Id = $id AND h.DeletedAt IS NOT NULL AND o.Id = h.ObservationId AND o.DeletedAt = h.DeletedAt", ("$id", id));
            foreach (var o in withIt) Purge("Observation", int.Parse(o, CultureInfo.InvariantCulture));
        }
        using (var c = _factory.CreateOpenConnection())
        {
            using var tx = c.BeginTransaction();
            if (Scalar(c, tx, $"SELECT DeletedAt FROM \"{table}\" WHERE Id = $id", ("$id", id)) is not string) return;
            void FilesOf(string sql) => files.AddRange(Strings(c, tx, sql, ("$id", id)));
            void Run(string sql) => Exec(c, tx, sql, ("$id", id));
            void Observations(string owner)
            {
                Exec(c, tx, """
                    DELETE FROM Reference WHERE ObservationId IN (SELECT Id FROM Observation WHERE OwnerKind = $k AND OwnerId = $id);
                    DELETE FROM Observation WHERE OwnerKind = $k AND OwnerId = $id;
                    """, ("$k", owner), ("$id", id));
            }
            void LinksTo(string kind) => Exec(c, tx, "DELETE FROM CalendarEventLink WHERE Kind = $k AND PrimaryId = $id", ("$k", kind), ("$id", id));

            switch (table)
            {
                case "JournalEntry":
                    FilesOf("SELECT ImagePath FROM JournalPhoto WHERE EntryId = $id");
                    Run("DELETE FROM JournalPhoto WHERE EntryId = $id");
                    Observations("JournalEntry");
                    LinksTo("JournalEntry");
                    break;
                case "CalendarEvent":
                    Run("DELETE FROM CalendarEventLink WHERE OwnerType = 'Event' AND OwnerId = $id");
                    break;
                case "Birthday":
                    Run("DELETE FROM CalendarEventLink WHERE OwnerType = 'Birthday' AND OwnerId = $id");
                    break;
                case "Recipe":
                    FilesOf("SELECT CoverImagePath FROM Recipe WHERE Id = $id");
                    // Its other versions stay together: the first of them takes its place.
                    Run("UPDATE Recipe SET VersionOfId = (SELECT MIN(Id) FROM Recipe WHERE VersionOfId = $id) WHERE VersionOfId = $id");
                    Run("UPDATE Recipe SET VersionOfId = NULL WHERE VersionOfId = Id AND Id <> $id");
                    Observations("Recipe");
                    LinksTo("Recipe");
                    break;
                case "Recueil":
                    // Its poems stay, without a collection (« Sans classement » takes them in at the next opening).
                    Run("UPDATE Poem SET RecueilId = NULL WHERE RecueilId = $id");
                    LinksTo("Recueil");
                    break;
                case "Poem":
                    FilesOf("SELECT ImagePath FROM Poem WHERE Id = $id");
                    Observations("Poem");
                    LinksTo("Poem");
                    break;
                case "Artwork":
                    FilesOf("SELECT CoverImagePath FROM Artwork WHERE Id = $id");
                    Run("DELETE FROM ArtworkEvaluation WHERE ArtworkId = $id");
                    Observations("Artwork");
                    LinksTo("Artwork");
                    break;
                case "WatchlistItem":
                    FilesOf("SELECT CoverImagePath FROM WatchlistItem WHERE Id = $id");
                    break;
                case "WishItem":
                    FilesOf("SELECT CoverImagePath FROM WishItem WHERE Id = $id");
                    break;
                case "SketchSession":
                    FilesOf("SELECT SheetPath FROM SketchSession WHERE Id = $id AND SheetPath IS NOT NULL");
                    Run("DELETE FROM SketchShot WHERE SessionId = $id");
                    break;
                case "Photo":
                    FilesOf("SELECT ImagePath FROM Photo WHERE Id = $id");
                    Run("UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = $id");
                    Observations("Photo");
                    LinksTo("Photo");
                    break;
                case "PhotoAlbum":
                    // Photos still in use (moved in after, or restored on their own) stay, without an album.
                    Run("UPDATE Photo SET AlbumId = NULL WHERE AlbumId = $id");
                    break;
                case "RefImage":
                    FilesOf("SELECT ImagePath FROM RefImage WHERE Id = $id");
                    Run("DELETE FROM SketchShot WHERE ImageId = $id");
                    Observations("RefImage");
                    LinksTo("RefImage");
                    break;
                case "ProjectTask":
                    // A stage: the tasks that went to the bin with it go too; those restored since stay, in the first stage.
                    Run("DELETE FROM ProjectTask WHERE StageId = $id AND DeletedAt = (SELECT DeletedAt FROM ProjectTask WHERE Id = $id)");
                    Run("UPDATE ProjectTask SET StageId = NULL WHERE StageId = $id");
                    break;
                case "PersonalProject":
                    Run("DELETE FROM ProjectTask WHERE ProjectId = $id");
                    LinksTo("PersonalProject");
                    break;
                case "Transition":
                    Run("DELETE FROM TransitionStep WHERE TransitionId = $id");
                    LinksTo("Transition");
                    break;
                case "Observation":
                    // What pointed at it goes (project links, its boxes on the canvases with their arrows - spelled out,
                    // the phone has no foreign keys - and a calendar link); a book highlight that mirrored it stays in
                    // the book, without its observation.
                    Run("""
                        DELETE FROM Reference WHERE ObservationId = $id;
                        DELETE FROM CanvasConnector WHERE FromElementId IN (SELECT Id FROM CanvasElement WHERE ObservationId = $id)
                            OR ToElementId IN (SELECT Id FROM CanvasElement WHERE ObservationId = $id);
                        DELETE FROM CanvasElement WHERE ObservationId = $id;
                        DELETE FROM CalendarEventLink WHERE Kind = 'Observation' AND SecondaryId = $id;
                        UPDATE BookHighlight SET ObservationId = NULL WHERE ObservationId = $id;
                        """);
                    break;
                case "JournalPhoto":
                    FilesOf("SELECT ImagePath FROM JournalPhoto WHERE Id = $id");
                    break;
                case "Book":
                    // Its highlights still here (those in the bin went first, above); the observations they fed stay in
                    // the Collections fiche, notes of their own by then.
                    FilesOf("SELECT FilePath FROM Book WHERE Id = $id");
                    FilesOf("SELECT CoverPath FROM Book WHERE Id = $id");
                    Run("DELETE FROM BookHighlight WHERE BookId = $id");
                    break;
                case "Ticket":
                    FilesOf("SELECT FilePath FROM Ticket WHERE Id = $id");
                    break;
                case "LearnWord":
                    // Its review state in the « mots » game (keyed by the word's CreatedAt, the same on every device).
                    Run("DELETE FROM LearnCard WHERE Game = 'mots' AND ItemKey = (SELECT CreatedAt FROM LearnWord WHERE Id = $id)");
                    break;
                case "ArtisticProject":
                    // Its canvas (boxes, with their image files, and arrows) and its Fil links - the foreign keys would
                    // cascade, spelled out as on the phone; the observations stay.
                    FilesOf("SELECT ImagePath FROM CanvasElement WHERE ProjectId = $id AND ImagePath IS NOT NULL");
                    Run("""
                        DELETE FROM CanvasConnector WHERE ProjectId = $id;
                        DELETE FROM CanvasElement WHERE ProjectId = $id;
                        DELETE FROM Reference WHERE ProjectId = $id;
                        """);
                    LinksTo("ArtisticProject");
                    break;
            }
            Run($"DELETE FROM \"{table}\" WHERE Id = $id");
            tx.Commit();
        }
        // The files once the rows are gone, each with its other versions (<root>.edit-*, the original of an edit), unless
        // some row (one in the bin included) still uses that picture (UnusedMediaFiles). In a profile slot only the files
        // named. A file that cannot be deleted now only takes some room.
        if (!files.Any(p => !string.IsNullOrWhiteSpace(p))) return;
        HashSet<string> used;
        using (var c = _factory.CreateOpenConnection()) used = UnusedMediaFiles.UsedRoots(c);
        var targets = UnusedMediaFiles.PurgeTargets(files, used, dir =>
        {
            if (AppPaths.InSlot) return [];
            var full = Path.GetDirectoryName(MediaStorage.ResolveFullPath(dir + "x"));
            return full is not null && Directory.Exists(full) ? Directory.EnumerateFiles(full).Select(Path.GetFileName).OfType<string>() : [];
        });
        foreach (var path in targets)
            try { MediaStorage.DeleteFile(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ helpers

    public static DateTime ParseStamp(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at : DateTime.MinValue;

    private static string Clean(string s)
    {
        var line = s.Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (line.StartsWith("[ ]", StringComparison.Ordinal) || line.StartsWith("[x]", StringComparison.OrdinalIgnoreCase)) line = line[3..].TrimStart();
        return line.Length > 120 ? line[..119] + "…" : line;
    }

    private static readonly Dictionary<string, bool> HasColumnCache = new();

    private static bool HasBinColumn(SqliteConnection c, string table)
    {
        var key = c.DataSource + "|" + table;
        lock (HasColumnCache)
            if (HasColumnCache.TryGetValue(key, out var known) && known) return true;
        var has = Scalar(c, null, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'DeletedAt'") is long n && n > 0;
        lock (HasColumnCache) HasColumnCache[key] = has;
        return has;
    }

    private static SqliteCommand Command(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        return cmd.ExecuteScalar();
    }

    private static List<string> Strings(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) if (!r.IsDBNull(0)) list.Add(r.GetString(0));
        return list;
    }
}
