using System.Security.Cryptography;
using System.Text;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;
using Microsoft.Data.Sqlite;

if (Environment.GetEnvironmentVariable("CHESS_DUELS") is { } duel) { ChessChecks.Duels(duel); return 0; }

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

// GAMES_ONLY=1: the chess, the break-in and the base alone, while they are tuned.
if (Environment.GetEnvironmentVariable("GAMES_ONLY") == "1") { ChessChecks.Run(Check); HeistChecks.Run(Check); MuseumChecks.Run(Check); PlaceChecks.Run(Check); await SeriesChecks.RunAsync(Check); return failures; }
if (Environment.GetEnvironmentVariable("MUSEUM_SIM") == "1") { MuseumChecks.Simulate(); return 0; }

// ---- Music suggestions: the chain's rules (MusicPicker). Same cases in android .../music/MusicPickerTest.kt. ----
{
    var now = new DateTime(2026, 12, 22, 18, 0, 0);
    MusicPicker.Context Ctx(string seed, string[] run, MusicListenStats? stats = null) => new(
        seed, run, (a, t) => false, (a, t) => false, stats ?? new MusicListenStats(), now);
    (string, string)[] pool = [("Thomas Fersen", "Les cravates"), ("Renan Luce", "Les voisines"), ("Bénabar", "Le dîner"), ("Vianney", "Je m'en vais")];

    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen"])) == 1, "suggestions : l'artiste de départ ne revient pas juste après lui");
    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen", "A", "B", "C", "D"])) == 0, "suggestions : l'artiste de départ revient après 4 autres titres");
    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen", "Renan Luce", "A"])) == 2, "suggestions : un autre artiste attend 3 titres");
    var skipped = new MusicListenStats([new MusicListen("Renan Luce", "Les voisines", now.AddDays(-3), true)]);
    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen"], skipped)) == 2, "suggestions : un titre passé est repoussé");
    var recent = new MusicListenStats([new MusicListen("Renan Luce", "Les voisines", now.AddHours(-2), false)]);
    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen"], recent)) == 2, "suggestions : un titre entendu il y a moins de 24 h attend");
    Check(MusicPicker.Pick([("Thomas Fersen", "Les cravates")], Ctx("Thomas Fersen", ["Thomas Fersen"])) == 0, "suggestions : faute d'autre choix, les règles d'artiste cèdent");
    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen", "A", "B", "C", "D", "E", "F"]) with { Fidelity = 0 }) == 1, "suggestions : fidélité 0, l'artiste de départ ne revient plus");
    Check(MusicPicker.Pick(pool, Ctx("Thomas Fersen", ["Thomas Fersen", "A"]) with { Fidelity = 10 }) == 0, "suggestions : fidélité 10, un titre sur deux");
    Check(MusicPicker.ArtistKey("The Beatles") == MusicPicker.ArtistKey("beatles") && MusicPicker.ArtistKey("Gaël Faye feat. Ben Mazué") == "gael faye",
        "suggestions : « The », accents et invités ignorés pour comparer les artistes");

    // « Lire des captures »: the model's answer cleaned, the words' lines given one tab per field.
    Check(ScreenshotReading.Clean("```\nMoujadara\n**Ingrédients**\n```") == "Moujadara\nIngrédients", "captures : clôtures de code et gras retirés");
    Check(ScreenshotReading.Clean("<think>bla</think>\nTitre") == "Titre", "captures : bloc de réflexion retiré");
    Check(ScreenshotReading.WordLines("Sérendipité\t\tHasard heureux.\t\tEx.\n- Callipyge : Aux belles fesses.") == "Sérendipité\tHasard heureux.\tEx.\nCallipyge\tAux belles fesses.",
        "captures : tabulations doublées réunies, « mot : définition » et puces lus");
    var read = RecipePaste.Parse(ScreenshotReading.Clean("Moujadara\nPour 4 personnes\nIngrédients\n250 g de lentilles\nPréparation\n1. Cuire.\nNotes\nAstuce : tiède."));
    Check(read.Title == "Moujadara" && read.Ingredients.Contains("250 g") && read.Instructions.Contains("Cuire") && read.Notes.Contains("tiède"),
        "captures : la réponse « recette » se range dans les champs");
    var cut = ScreenshotReading.TakePhoto("Titre\nNotes\nPhoto: 2 [185, 210, 1000, 470]", 2);
    Check(cut.Text == "Titre\nNotes" && cut.Photo is { Picture: 1, Right: 1 } b && Math.Abs(b.Left - 0.2) < 1e-9 && Math.Abs(b.Bottom - 0.455) < 1e-9,
        "captures : la photo du plat est repérée, sa ligne retirée du texte");
    Check(new[] { "Photo: none", "Photo: 3 [0, 0, 1000, 500]", "Photo: 1 [500, 500, 100, 900]", "Photo: 1 [0, 0, 40, 40]" }.All(l => ScreenshotReading.TakePhoto("Titre\n" + l, 2) is { Text: "Titre", Photo: null }),
        "captures : pas de photo, ou cadre absurde : recette sans couverture");
}

var baseDir = AppPaths.Base;
var marker = "plaintext-marker-" + Guid.NewGuid().ToString("N");
var markerBytes = Encoding.UTF8.GetBytes(marker);

// ---- Music titles: the PC, the server and the phone tidy a file's name alike (MusicTitles). The SAME cases are read
// by android app/src/test/.../music/MusicTitlesTest.kt, from tests/music-titles.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "music-titles.tsv"))) dir = dir.Parent;
    Check(dir is not null, "titres musique : tests/music-titles.tsv trouvé");
    if (dir is not null)
    {
        foreach (var line in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "music-titles.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var p = line.Split('\t');
            var (title, artist) = MusicTitles.Tidy(p[0], p[1], p[2], p[4].Split(';', StringSplitOptions.RemoveEmptyEntries), p[3] == "1");
            Check(title == p[5] && artist == p[6], $"titres musique : « {p[0]} » → « {title} » / « {artist} »" +
                (title == p[5] && artist == p[6] ? "" : $" (attendu « {p[5]} » / « {p[6]} »)"));
        }
    }
}

// ---- Playlist links (PlaylistLinks): the same cases as the phone's PlaylistLinksTest, from tests/playlist-links.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "playlist-links.tsv"))) dir = dir.Parent;
    Check(dir is not null, "playlists : tests/playlist-links.tsv trouvé");
    if (dir is not null)
        foreach (var p in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "playlist-links.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            var kind = PlaylistLinks.KindOf(p[0]).ToString().ToLowerInvariant();
            var video = PlaylistLinks.HasVideo(p[0]) ? "1" : "0";
            var only = PlaylistLinks.VideoOnly(p[0]);
            Check(kind == p[1] && video == p[2] && only == p[3], $"playlists : « {p[0]} » → {kind} / {video} / {only}");
        }
}

// ---- Global search rules (SearchCore): the same answers as the phone's SearchCoreTest, from tests/search-core.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "search-core.tsv"))) dir = dir.Parent;
    Check(dir is not null, "recherche : tests/search-core.tsv trouvé");
    if (dir is not null)
    {
        static string Esc(string s) => s.Replace("\\n", "\n");
        foreach (var p in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "search-core.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            string got, expected;
            switch (p[0])
            {
                case "fold":
                    (got, expected) = (TextFold.Fold(p[1]), p[2]);
                    break;
                case "rank":
                    var q = TextFold.Fold(p[1]);
                    var body = p[3].Split('|').Select(Esc).ToArray();
                    var rank = SearchCore.Rank(q, Esc(p[2]), body);
                    got = $"{rank?.ToString() ?? ""} | {(rank is null ? Esc(p[2]) : SearchCore.Snippet(q, Esc(p[2]), body))}";
                    expected = $"{p[4]} | {p[5]}";
                    break;
                case "order":
                    var items = p[1].Split('|').Select(x => x.Split(':')).Select(x => (int.Parse(x[1]), x[0], x[0]));
                    (got, expected) = (string.Join("|", SearchCore.Order(items, 50)), p[2]);
                    break;
                default: // notetitle
                    (got, expected) = (SearchCore.NoteTitle(Esc(p[1])), p[2]);
                    break;
            }
            Check(got == expected, $"recherche : {p[0]} « {p[1][..Math.Min(p[1].Length, 30)]} » → « {got} »" + (got == expected ? "" : $" (attendu « {expected} »)"));
        }
    }
}

// ---- Collections rules (axis order, the day's shift, Film/Animation order): the same answers as the phone's
// CollectionsRulesTest, from tests/collections-rules.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "collections-rules.tsv"))) dir = dir.Parent;
    Check(dir is not null, "collections : tests/collections-rules.tsv trouvé");
    if (dir is not null)
    {
        foreach (var p in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "collections-rules.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            string got, expected;
            switch (p[0])
            {
                case "axisorder":
                    var axes = p[1].Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).ToList();
                    (got, expected) = (string.Join("|", AxisOrder.UsedFirst(axes, a => a[0], a => a[1] == "1").Select(a => a[0])), p[2]);
                    break;
                case "filmshift":
                    (got, expected) = (TonightPick.ShiftFor(p[1].Length == 0 ? null : p[1], int.Parse(p[2]), p[3]).ToString(), p[4]);
                    break;
                case "watchmove":
                    (got, expected) = (WatchlistItem.SeenCategory((WatchlistCategory)int.Parse(p[1])).ToString(), p[2]);
                    break;
                case "wishkinds":
                    (got, expected) = (string.Join("|", WishLists.Kinds(p[1])), p[2]);
                    break;
                case "wishdone":
                    (got, expected) = (WishLists.DoneCategory(p[1], p[2])?.ToString() ?? "-", p[3]);
                    break;
                case "wishtoread":
                    (got, expected) = (WishLists.OffersToRead(p[1], p[2]) ? "yes" : "no", p[3]);
                    break;
                case "wishpick":
                    var wishes = p[1].Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('~'))
                        .Select(x => new WishItem { List = WishLists.Read, Kind = WishLists.Livre, CreatedAt = x[0], Title = x[1], Priority = int.Parse(x[2]) });
                    (got, expected) = (WishLists.Pick(wishes, DateOnly.Parse(p[2]), int.Parse(p[3]))?.Title ?? "", p[4]);
                    break;
                case "inspmatch":
                    (got, expected) = (Inspirations.Matches(p[1], p[2], p[3], p[4].Length == 0 ? null : p[4], p[5]) ? "yes" : "no", p[6]);
                    break;
                default: // shown
                    (got, expected) = (string.Join("|", TonightPick.Kinds(p[1] == "1", p[2] == "1").Select(k => k == WatchlistCategory.Film ? "Film" : "Animation")), p[3]);
                    break;
            }
            Check(got == expected, $"collections : {p[0]} « {p[1]} » → « {got} »" + (got == expected ? "" : $" (attendu « {expected} »)"));
        }
    }
}

// ---- Personal journal search and tags (JournalSearch): the same answers as the phone's JournalSearchTest, from
// tests/journal-search.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "journal-search.tsv"))) dir = dir.Parent;
    Check(dir is not null, "journal : tests/journal-search.tsv trouvé");
    if (dir is not null)
    {
        foreach (var p in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "journal-search.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            var (got, expected) = p[0] switch
            {
                "tags" => (string.Join("|", JournalSearch.ParseTags(p[1])), p[2]),
                "inuse" => (string.Join("|", JournalSearch.TagsInUse(p[1].Split('|'))), p[2]),
                "suggest" => (string.Join("|", JournalSearch.SuggestTags(p[1], p[2].Split('|'))), p[3]),
                "complete" => (JournalSearch.CompleteTag(p[1], p[2]), p[3]),
                _ => (JournalSearch.Matches(p[1], p[2], p[3], p[4], p[5]) ? "yes" : "no", p[6]),
            };
            Check(got == expected, $"journal : {p[0]} « {string.Join(" / ", p.Skip(1).Take(5))} » → « {got} »" + (got == expected ? "" : $" (attendu « {expected} »)"));
        }
    }
}

// ---- « Coller une recette » (RecipePaste): pasted text → title, ingredients, steps, notes. ----
{
    var withHeaders = RecipePaste.Parse("Houmous maison\r\n\r\nIngrédients :\r\n- 250 g de pois chiches\r\n• 2 c. à soupe de tahini\r\nSel\r\n\r\nPréparation\r\n1. Mixer les pois chiches.\r\n2. Ajouter le tahini.\r\nTemps de repos : 1 h\r\nConseils :\r\nServir tiède.");
    Check(withHeaders.Title == "Houmous maison", $"coller : titre « {withHeaders.Title} »");
    Check(withHeaders.Ingredients == "250 g de pois chiches\n2 c. à soupe de tahini\nSel", $"coller : ingrédients « {withHeaders.Ingredients} »");
    Check(withHeaders.Instructions == "1. Mixer les pois chiches.\n2. Ajouter le tahini.", $"coller : étapes « {withHeaders.Instructions} »");
    Check(withHeaders.Notes == "Temps de repos : 1 h\nServir tiède.", $"coller : notes « {withHeaders.Notes} »");

    var plain = RecipePaste.Parse("Taboulé\nPour 4 personnes\n200 g de boulgour\n1 botte de persil\nRincer le boulgour et le laisser gonfler.\n3 tomates en dés, à ajouter à la fin");
    Check(plain.Ingredients == "Pour 4 personnes\n200 g de boulgour\n1 botte de persil", $"coller sans titres : ingrédients « {plain.Ingredients} »");
    Check(plain.Instructions == "Rincer le boulgour et le laisser gonfler.\n3 tomates en dés, à ajouter à la fin", $"coller sans titres : étapes « {plain.Instructions} »");
    Check(RecipePaste.Parse("  ").Title == "Recette collée", "coller : texte vide → « Recette collée »");
}

// ---- Photo dates from file names (PhotoNameDate): the same answers as the phone's PhotoNameDateTest, from
// tests/photo-name-dates.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "photo-name-dates.tsv"))) dir = dir.Parent;
    Check(dir is not null, "dates de photos : tests/photo-name-dates.tsv trouvé");
    if (dir is not null)
    {
        foreach (var p in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "photo-name-dates.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            var got = PhotoNameDate.Parse(p[0])?.ToString("yyyy-MM-dd HH:mm:ss") ?? "";
            var expected = p.Length > 1 ? p[1] : "";
            Check(got == expected, $"dates de photos : « {p[0]} » → « {got} »" + (got == expected ? "" : $" (attendu « {expected} »)"));
        }
    }
}

// ---- EXIF orientation (grids and viewers turn camera pictures upright): a minimal JPEG header with the tag. ----
{
    static byte[] Jpeg(bool little, ushort orientation)
    {
        byte[] U16(int v) => little ? [(byte)v, (byte)(v >> 8)] : [(byte)(v >> 8), (byte)v];
        byte[] U32(int v) => little ? [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)] : [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        var tiff = new List<byte>(little ? "II"u8.ToArray() : "MM"u8.ToArray());
        tiff.AddRange(U16(42)); tiff.AddRange(U32(8)); tiff.AddRange(U16(2));
        tiff.AddRange(U16(0x010F)); tiff.AddRange(U16(2)); tiff.AddRange(U32(4)); tiff.AddRange(U32(0)); // Make (ignored)
        tiff.AddRange(U16(0x0112)); tiff.AddRange(U16(3)); tiff.AddRange(U32(1)); tiff.AddRange(U16(orientation)); tiff.AddRange(U16(0));
        tiff.AddRange(U32(0));
        var app1 = new List<byte>("Exif\0\0"u8.ToArray()); app1.AddRange(tiff);
        var len = app1.Count + 2;
        var file = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xE1, (byte)(len >> 8), (byte)len };
        file.AddRange(app1);
        file.AddRange(new byte[] { 0xFF, 0xDA, 0x00, 0x02, 0xFF, 0xD9 });
        return file.ToArray();
    }
    Check(ExifOrientation.Read(Jpeg(true, 6)) == 6 && ExifOrientation.QuarterTurns(6) == 1, "EXIF : orientation 6 (Intel) → un quart de tour");
    Check(ExifOrientation.Read(Jpeg(false, 8)) == 8 && ExifOrientation.QuarterTurns(8) == 3, "EXIF : orientation 8 (Motorola) → trois quarts");
    Check(ExifOrientation.Read(Jpeg(true, 1)) == 1 && ExifOrientation.QuarterTurns(3) == 2, "EXIF : droite / 180°");
    Check(ExifOrientation.Read("\x89PNG\r\n"u8) == 1 && ExifOrientation.Read(Jpeg(true, 6).AsSpan(0, 20)) == 1, "EXIF : PNG ou en-tête coupé → droit");
}

// ---- « Il y a N ans » (MemoryPick): ±3 days of today in the nearest earlier year, as the phone. ----
{
    var today = new DateTime(2026, 12, 9);
    DateTime[] days = [new(2025, 12, 12), new(2025, 12, 20), new(2023, 12, 9), new(2026, 12, 8)];
    var pick = MemoryPick.Nearest(days, d => d, today);
    Check(pick is { Years: 1 } p1 && p1.Items.SequenceEqual([new DateTime(2025, 12, 12)]), "souvenir : 3 jours d'écart l'an dernier → il y a 1 an");
    Check(MemoryPick.Nearest([new DateTime(2025, 12, 13), new DateTime(2023, 12, 10)], d => d, today) is { Years: 3 }, "souvenir : 4 jours d'écart ignoré, 2023 → il y a 3 ans");
    Check(MemoryPick.Nearest([new DateTime(2026, 12, 8)], d => d, today) is null, "souvenir : rien cette année");
    Check(MemoryPick.Nearest([new DateTime(2025, 12, 31)], d => d, new DateTime(2027, 1, 2)) is { Years: 1 }, "souvenir : à cheval sur le nouvel an");
}

// ---- The calendar's add field (QuickAdd): the PC and the phone read « ven 19h30 dîner » alike. The SAME cases are
// read by android app/src/test/.../calendar/QuickAddTest.kt, from tests/calendar-quick-add.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "calendar-quick-add.tsv"))) dir = dir.Parent;
    Check(dir is not null, "ajout rapide : tests/calendar-quick-add.tsv trouvé");
    if (dir is not null)
    {
        foreach (var p in File.ReadAllLines(Path.Combine(dir.FullName, "tests", "calendar-quick-add.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            string Col(int i) => i < p.Length ? p[i] : "";
            var parsed = QuickAdd.Parse(p[1], DateOnly.ParseExact(p[0], "yyyy-MM-dd"));
            var got = string.Join(" | ", parsed.Title, parsed.Date?.ToString("yyyy-MM-dd") ?? "",
                parsed.Hour is int h ? $"{h:D2}:{parsed.Minute ?? 0:D2}" : "", QuickAdd.Describe(parsed),
                QuickAdd.GuessKind(p[1]) is CalendarEventKind.Rendezvous ? "Rendez-vous" : "");
            var expected = string.Join(" | ", Col(2), Col(3), Col(4), Col(5), Col(6));
            Check(got == expected, $"ajout rapide : « {p[1]} » → « {got} »" + (got == expected ? "" : $" (attendu « {expected} »)"));
        }
    }
}

// ---- Organisation: moving a task or a step (LineOrder.Move) ----
{
    Check(LineOrder.Move([1, 2, 3], 3, -1) is [1, 3, 2] && LineOrder.Move([1, 2, 3], 1, 1) is [2, 1, 3], "lignes : monter, descendre");
    Check(LineOrder.Move([1, 2, 3], 1, -1) is null && LineOrder.Move([1, 2, 3], 3, 1) is null && LineOrder.Move([1, 2], 9, 1) is null,
        "lignes : la première ne monte pas, la dernière ne descend pas");
    var listItems = QuickNoteChecklist.Items("[ ] Cartons\n[x] Bail signé\n\n[ ]   \nÉlectricité");
    Check(listItems.Count == 3 && listItems[0] == ("Cartons", false) && listItems[1] == ("Bail signé", true) && listItems[2] == ("Électricité", false),
        "notes : « Vers projet » lit une tâche par ligne, faites comprises, vides ignorées");
    var toProject = QuickNoteChecklist.ToProject("[ ] Déménagement\n[ ] Cartons\n[x] Bail signé");
    Check(toProject is { Title: "Déménagement" } projectOf3 && projectOf3.Tasks.Count == 2 && projectOf3.Tasks[0] == ("Cartons", false) && projectOf3.Tasks[1] == ("Bail signé", true),
        "notes : « Vers projet » prend la première ligne pour titre, pas aussi pour première tâche");
    Check(QuickNoteChecklist.ToProject("[ ] Cartons") is { Title: "Cartons" } projectOf1 && projectOf1.Tasks.Count == 1 && QuickNoteChecklist.ToProject("\n[ ]  ") is null,
        "notes : « Vers projet » d'une seule ligne garde sa tâche ; liste vide, rien");
}

// ---- « Plats de la semaine »: the PC and the phone pick the same dishes (WeekDishes). The SAME cases are read by
// android app/src/test/.../journaux/WeekDishesTest.kt, from tests/week-dishes.tsv. ----
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "week-dishes.tsv"))) dir = dir.Parent;
    Check(dir is not null, "plats de la semaine : tests/week-dishes.tsv trouvé");
    if (dir is not null)
    {
        var lines = File.ReadAllLines(Path.Combine(dir.FullName, "tests", "week-dishes.tsv")).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        var recipes = lines.Where(p => p[0] == "R").Select(p => (Title: p[1], Ingredients: p[2], Category: p[3], Last: p[4].Length > 0 ? DateOnly.Parse(p[4]) : (DateOnly?)null))
            .Select(r => new Tuple<string, string, string, DateOnly?>(r.Title, r.Ingredients, r.Category, r.Last)).ToList();
        foreach (var w in lines.Where(p => p[0] == "W"))
        {
            var monday = DateOnly.Parse(w[1]);
            var picks = WeekDishes.Pick(recipes, r => r.Item1, r => r.Item2, r => r.Item3, r => r.Item4 is { } d && d < monday ? d : null, monday, int.Parse(w[2]));
            var got = string.Join(";", picks.Select(p => p.Item1 + (p.Item1 == "Moujaddara" ? " (" + p.Item2 + ")" : "")));
            Check(got == w[3], $"plats de la semaine : semaine du {w[1]}, décalage {w[2]} → {got}" + (got == w[3] ? "" : $" (attendu {w[3]})"));
        }
    }
}

// ---- « Ce soir »: the PC and the phone pick the same film on the same evening (TonightPick). The SAME fixture and
// answers are in android app/src/test/.../collections/TonightPickTest.kt — change both together. ----
{
    var fixture = new[]
    {
        new WatchlistItemFx("2026-11-12T09:00:00", "Persepolis", 2),
        new WatchlistItemFx("2026-10-01T20:15:00.0000000+02:00", "Le Voyage de Chihiro", 3),
        new WatchlistItemFx("2026-11-30T22:41:07.1234567+01:00", "Caramel", 1),
        new WatchlistItemFx("2026-10-01T20:15:00.0000000+02:00", "Amélie", 1),
        new WatchlistItemFx("2026-09-30T18:00:00.0000000+02:00", "Wadjda", 0),
    };
    (string Day, int Shift, string Expected)[] cases =
    [
        ("2026-12-03", 0, "Persepolis"), ("2026-12-04", 0, "Le Voyage de Chihiro"), ("2026-12-25", 0, "Le Voyage de Chihiro"), ("2027-01-01", 0, "Persepolis"),
        ("2026-06-15", 0, "Persepolis"), ("2026-12-05", 0, "Le Voyage de Chihiro"), ("2026-12-06", 0, "Persepolis"), ("2026-12-07", 0, "Le Voyage de Chihiro"), ("2026-12-08", 0, "Amélie"), ("2026-12-09", 0, "Le Voyage de Chihiro"), ("1970-01-01", 0, "Caramel"),
        ("2026-12-03", 1, "Caramel"), ("2026-12-03", 2, "Wadjda"), ("2026-12-03", -1, "Le Voyage de Chihiro"),
    ];
    foreach (var (dayText, shift, expected) in cases)
    {
        var day = DateOnly.ParseExact(dayText, "yyyy-MM-dd");
        var epochDay = day.DayNumber - new DateOnly(1970, 1, 1).DayNumber;
        string? PickOf(IEnumerable<WatchlistItemFx> items) =>
            AkashicRecords.Domain.TonightPick.Pick(items, w => w.AddedAt, w => w.Title, w => w.Priority, epochDay, shift)?.Title;
        var got = PickOf(fixture);
        Console.WriteLine($"     tonight {dayText} shift {shift}: {got}");
        Check(got == expected, $"ce soir: {dayText} shift {shift} picks {expected}");
        Check(PickOf(fixture.Reverse()) == got, $"ce soir: {dayText} shift {shift} whatever the list order");
    }
    Check(AkashicRecords.Domain.TonightPick.Pick(Array.Empty<WatchlistItemFx>(), w => w.AddedAt, w => w.Title, w => w.Priority, 20_000) is null, "ce soir: empty list, no pick");
    var real = new AkashicRecords.Domain.WatchlistItem { Title = "Caramel", AddedAtText = "2026-11-30T22:41:07.1234567+01:00", Priority = AkashicRecords.Domain.WatchPriority.WantToWatch };
    Check(AkashicRecords.Domain.TonightPick.Pick([real], new DateOnly(2026, 12, 3)) == real, "ce soir: a single film is always the pick");
}

// ---- Stored dates read back as written (a journal day written at midnight +01:00 stays that day in any zone) ----
{
    var day = StoredDate.AsWritten("2026-12-03T00:00:00.0000000-11:00"); // far from any zone this runs in
    Check(day.Date == new DateTime(2026, 12, 3) && day.Hour == 0 && day.Kind == DateTimeKind.Local, "stored date with an offset: the day and hour as written");
    Check(StoredDate.AsWritten("2026-12-03T00:00:00").ToString("O") == "2026-12-03T00:00:00.0000000", "stored date without an offset (phone): unchanged, written back the same");
    Check(StoredDate.AsWritten("2026-12-03T23:30:00Z") is { Day: 3, Hour: 23, Kind: DateTimeKind.Utc }, "stored UTC date: as written");
}

// ---- Wipe: a file another program holds open keeps its own name (the next sweep finds it), then goes ----
{
    var dir = Path.Combine(Path.GetTempPath(), "akashic-wipe-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    var f = Path.Combine(dir, "~tbusy.safetensors");
    File.WriteAllBytes(f, new byte[300_000]);
    using (var held = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) // like ComfyUI's mapping
    {
        var gone = AkashicRecords.Infrastructure.Storage.Wipe.File(f);
        Check(!gone && File.Exists(f) && Directory.GetFiles(dir).Length == 1, "wipe of a busy file: fails, nothing renamed, the file keeps its name");
    }
    Check(AkashicRecords.Infrastructure.Storage.Wipe.File(f) && Directory.GetFiles(dir).Length == 0, "wipe once released: gone, nothing left under another name");
    Directory.Delete(dir, true);
}

// ---- Windows Recycle Bin records ($I) and restore / delete, on a made-up bin folder (never the real one) ----
{
    var at = new DateTime(2026, 11, 20, 14, 30, 5, DateTimeKind.Local);
    var v2 = RecycleBin.ParseInfo(RecycleBin.MakeInfo(@"C:\Users\x\Pictures\Été 2026\IMG_0001.jpg", 123_456, at));
    Check(v2 is { } p2 && p2.Path == @"C:\Users\x\Pictures\Été 2026\IMG_0001.jpg" && p2.Size == 123_456 && p2.DeletedAt == at, "recycle bin: version 2 record read");
    var v1Bytes = new byte[24 + 520];
    BitConverter.GetBytes(1L).CopyTo(v1Bytes, 0);
    BitConverter.GetBytes(42L).CopyTo(v1Bytes, 8);
    BitConverter.GetBytes(at.ToFileTime()).CopyTo(v1Bytes, 16);
    Encoding.Unicode.GetBytes(@"D:\old.mp4").CopyTo(v1Bytes, 24);
    Check(RecycleBin.ParseInfo(v1Bytes) is { } p1 && p1.Path == @"D:\old.mp4" && p1.Size == 42 && p1.DeletedAt == at, "recycle bin: version 1 record read");
    Check(RecycleBin.ParseInfo(new byte[10]) is null && RecycleBin.ParseInfo(new byte[40]) is null, "recycle bin: not a record is refused");
    var cut = RecycleBin.MakeInfo(@"C:\a.jpg", 1, at);
    Check(RecycleBin.ParseInfo(cut[..^4]) is null, "recycle bin: a cut record is refused");

    var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\p\a.jpg", @"C:\p\a (restauré).jpg" };
    Check(RecycleBin.RestoreTarget(@"C:\p\b.jpg", taken.Contains) == @"C:\p\b.jpg", "recycle bin: restored to its old place when free");
    Check(RecycleBin.RestoreTarget(@"C:\p\a.jpg", taken.Contains) == @"C:\p\a (restauré 2).jpg", "recycle bin: « (restauré) » names when taken");

    var bin = Path.Combine(baseDir, "fake-recycle-bin", Guid.NewGuid().ToString("N"));
    var back = Path.Combine(baseDir, "fake-restored", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(bin);
    File.WriteAllBytes(Path.Combine(bin, "$IABC123.jpg"), RecycleBin.MakeInfo(Path.Combine(back, "sub", "photo.jpg"), 3, at));
    File.WriteAllBytes(Path.Combine(bin, "$RABC123.jpg"), new byte[] { 1, 2, 3 });
    File.WriteAllBytes(Path.Combine(bin, "$IDEF456.png"), RecycleBin.MakeInfo(Path.Combine(back, "gone.png"), 2, at.AddDays(-1)));
    File.WriteAllBytes(Path.Combine(bin, "$RDEF456.png"), new byte[] { 9, 9 });
    File.WriteAllBytes(Path.Combine(bin, "$IORPHAN.jpg"), RecycleBin.MakeInfo(@"C:\nothing.jpg", 1, at)); // content gone
    Directory.CreateDirectory(Path.Combine(bin, "$RFOLD01"));
    File.WriteAllBytes(Path.Combine(bin, "$RFOLD01", "in.txt"), new byte[] { 7 });
    File.WriteAllBytes(Path.Combine(bin, "$IFOLD01"), RecycleBin.MakeInfo(Path.Combine(back, "dossier"), 1, at.AddDays(-2)));
    var items = RecycleBin.ListFolder(bin).OrderByDescending(i => i.DeletedAt).ToList();
    Check(items.Count == 3 && items[0].Name == "photo.jpg" && items[1].Name == "gone.png" && items[2].IsFolder, "recycle bin: listed, orphan record skipped");

    var restored = RecycleBin.Restore(items[0]);
    Check(restored == Path.Combine(back, "sub", "photo.jpg") && File.ReadAllBytes(restored).Length == 3
          && !File.Exists(items[0].DataPath) && !File.Exists(items[0].InfoPath), "recycle bin: restore moves the file back, folder made again");
    File.WriteAllBytes(Path.Combine(back, "gone.png"), new byte[] { 5 });
    var second = RecycleBin.Restore(items[1]);
    Check(second == Path.Combine(back, "gone (restauré).png") && File.ReadAllBytes(second).SequenceEqual(new byte[] { 9, 9 }), "recycle bin: restore beside a file now there");
    RecycleBin.DeleteForGood(items[2]);
    Check(!Directory.Exists(items[2].DataPath) && !File.Exists(items[2].InfoPath) && File.Exists(Path.Combine(bin, "$IORPHAN.jpg")), "recycle bin: delete for good removes both, nothing else");
    Directory.Delete(bin, recursive: true);
    Directory.Delete(back, recursive: true);
}

// ---- Key derivation: fixed vectors ----
var vector = ProfileSlotKey.Derive("correct horse battery staple");
Console.WriteLine("vector passphrase : correct horse battery staple");
Console.WriteLine("vector master     : " + Convert.ToHexString(vector.Master).ToLowerInvariant());
Console.WriteLine("vector dbKey      : " + vector.DbKeyHex);
Console.WriteLine("vector fileKey    : " + Convert.ToHexString(vector.FileKey).ToLowerInvariant());
Console.WriteLine("vector nameKey    : " + Convert.ToHexString(vector.NameKey).ToLowerInvariant());
Console.WriteLine("vector slotId     : " + vector.SlotId);
Console.WriteLine("vector name(media\\covers\\a.jpg) : " + AppPaths.KeyedName(vector.NameKey, @"media\covers\a.jpg"));
var vc = vector.CacheKeys;
Console.WriteLine("vector storeId    : " + vc.StoreId);
Console.WriteLine("vector proof      : " + vc.Proof);
Console.WriteLine("vector rowKey     : " + Convert.ToHexString(vc.RowKey).ToLowerInvariant());
Console.WriteLine("vector rowIdKey   : " + Convert.ToHexString(vc.RowIdKey).ToLowerInvariant());
Console.WriteLine("vector rowId(Recipe, s1) : " + vc.RowId("Recipe", "s1"));
Console.WriteLine("vector sealed(\"{\\\"t\\\":1}\", aad k) : " + vc.Seal("{\"t\":1}"u8.ToArray(), "k"));
Console.WriteLine("vector label(n, media/a.jpg) : " + vc.SealLabel("n", "media/a.jpg"));
Check(vc.StoreId.Length == 32 && vc.StoreId != vector.SlotId[..24] && vc.Proof.Length == 64, "cache store id and proof");
Check(vc.OpenLabel("n", vc.SealLabel("n", "media/a.jpg")) == "media/a.jpg" && vc.OpenLabel("m", vc.SealLabel("n", "x")) is null, "sealed labels bound to their object");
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

// ---- « La conquête » (ConquestRun + ConquestBoard, pure; the phone's Conquest.kt is compared move for move with conquete-pc.txt) ----
{
    var run = ConquestRun.New(1);
    Check(string.Concat(Enumerable.Range(1, 5).Select(ConquestRun.Rank)) == "DCBAS" && run.NextPicture([]) == 1 && run.NextPicture([1]) == 2 && run.NextPicture([1, ConquestRun.Stage(2)]) == 3 && run.NextPicture([.. Enumerable.Range(1, 5).Select(ConquestRun.Stage)]) == 0,
        "conquest: one board per rank, every picture made ahead");
    run.GoOn();
    Check(run.Board == 1, "conquest: no next board before a win");
    run.LoseLife();
    run.WinBoard(81, 22);
    Check(run is { Phase: ConquestRun.Won, Coins: 81 + 66 + 20 }, "conquest: coins of a win");
    run.GoOn();
    Check(run is { Board: 2, Lives: 3, Phase: ConquestRun.Play }, "conquest: a life comes back on the next board");
    for (var i = 0; i < 3; i++) run.LoseLife();
    run.WinBoard(90, 50);
    Check(run is { IsOver: true, Coins: 167 } && run.NextPicture([]) == 0 && ConquestRun.FromJson(run.ToJson())!.ToJson() == run.ToJson(), "conquest: lost, the pictures and coins won stay");
    Check(RogueRun.FromJson(run.ToJson()) is null && ConquestRun.FromJson(RogueRun.New(0, 0, 1, [], DateTime.UtcNow).ToJson()) is null && ConquestRun.FromJson(ConquestRun.Mark) is null,
        "conquest: never taken for a 15-floor run, nor the other way");

    // Up through the middle to the other side: the half without the blob is won, and the outline shrinks with it.
    var board = new ConquestBoard(1, 4);
    var hits = 0;
    var piece = false;
    for (var i = 0; i < 4000 && !piece; i++)
    {
        var what = board.Tick(ConquestBoard.Up);
        hits += what == ConquestBoard.Event.Hit ? 1 : 0;
        piece = what is ConquestBoard.Event.Piece or ConquestBoard.Event.Won;
    }
    var area = board.Outlines().Sum(l => Enumerable.Range(0, l.Count).Sum(i => l[i].X * l[(i + 1) % l.Count].Y - l[(i + 1) % l.Count].X * l[i].Y)) / 2;
    Check(piece && !board.Drawing && board.Percent is >= 45 and <= 55 && area == ConquestBoard.Inner * ConquestBoard.Inner - board.TakenCells
          && board.Blobs.All(b => board.Cell((int)b.X, (int)b.Y) == ConquestBoard.Hidden), $"conquest: a line across wins the side without the blob ({board.Percent} %, {hits} hits)");
}

// ---- « Les échecs à otages » (ChessChecks.cs) ----
ChessChecks.Run(Check);
HeistChecks.Run(Check);
MuseumChecks.Run(Check);
PlaceChecks.Run(Check);
await SeriesChecks.RunAsync(Check);
// ---- « La vente aux enchères » (AuctionSale, pure; the phone's Auction.kt is compared sale for sale with encheres-pc.txt) ----
{
    var all = Enumerable.Range(1, 400).Select(i => AuctionSale.New((ulong)i * 7919)).ToList();
    Check(all.All(s => string.Concat(Enumerable.Range(1, 6).Select(s.Rank).Order()) == "ABCDDS" && s.Stages()[..3].All(x => x != 15) && s.Titles().Distinct().Count() == 6
                       && Enumerable.Range(1, 6).Select(s.Theme).Distinct().Count() == 4),
        "auction: two D and one of each rank, no S in the first half, six different titles, every theme");
    var lotStages = Enumerable.Range(1, 15).Select(i => ("N" + i, "One grown adult, x. Scene: Thing " + i + ". Look: a photo", "[]")).ToList();
    var lots = all[0].Stages();
    var asked = LadderPrompts.LotTitlesQuestion(LadderCriteria.Join("une fée", [("a", "b")], "35 ans"), lots.Select(x => lotStages[x - 1].Item2).ToList());
    var titled = LadderPrompts.WithLotTitles(lotStages, lots, LadderPrompts.ParseLotTitles("{\"titles\":[\"« T1 »\",\"T2.\",\"T3\",\"T4\",\"T5\",\"T6\"]}", 6)!);
    Check(asked.Contains("« une fée, 35 ans ».") && asked.Contains("1. Thing " + lots[0] + "\n2. Thing " + lots[1] + "\n") && !asked.Contains("grown") && !asked.Contains("a photo") && LadderPrompts.ParseLotTitles("{\"titles\":[\"a\",\"\"]}", 2) is null
          && Enumerable.Range(1, 6).All(l => all[0].Title(l, LadderPrompts.LotTitle(titled[lots[l - 1] - 1].Enemies)) == "T" + l)
          && all[0].Title(1, LadderPrompts.LotTitle("[]")) == all[0].Title(1) && titled.Count(x => x.Enemies == "[]") == 9,
        "auction: each lot's title is asked after its own picture and found again; the fixed title without one");
    var overspent = 0;
    var broke = 0;
    foreach (var s in all)
    {
        for (var k = 0; !s.IsOver; k++)
        {
            var left = 260 - s.Spent;
            if (s.Phase == AuctionSale.Show) s.Open();
            else if (s.Phase == AuctionSale.Sold) s.GoOn();
            else if (s.CanRaise(left, k % 4 == 0)) s.RaiseBid(left, k % 4 == 0);
            else s.Leave();
            if (s.Spent > 260 || GameState.Coins(s.ToJson()) != -s.Spent) overspent++;
            if (s.Purses.Any(p => p < 0) || s.Phase == AuctionSale.Bidding && s.Holder == AuctionSale.Me) broke++;
        }
    }
    Check(overspent == 0 && broke == 0 && all.Any(s => s.Spent > 0), $"auction: never more than one's coins, for anyone; never holding the bid between two choices ({overspent}, {broke})");
    var sale = AuctionSale.New(5);
    var older = AuctionSale.FromJson(sale.ToJson())!;
    sale.RaiseBid(1000, false);
    Check(sale.Moves == 0, "auction: nothing is bid before the bidding opens");
    sale.Open();
    sale.RaiseBid(0, false);
    Check(sale.Holder != AuctionSale.Me && sale.Moves == 1, "auction: no coins, no bid");
    sale.Stop();
    Check(!sale.IsOver && AuctionSale.IsAhead(sale, older) && !AuctionSale.IsAhead(older, sale) && AuctionSale.FromJson(sale.ToJson())!.ToJson() == sale.ToJson(), "auction: never left in the middle of a lot; written and read back");
    for (var i = 0; i < 100 && sale.Phase == AuctionSale.Bidding; i++) sale.RaiseBid(100000, true);
    Check(sale.HasWon(1) && GameState.Won(sale.ToJson()) is [var won] && won == sale.Stage(1) && GameState.Kind(sale.ToJson()) == "auction" && sale.Vexed, "auction: a rich player wins the lot, its picture counts");
    // The special sales: pictures of ended conquests never won.
    List<AuctionSale.Find> Wait(int n) => Enumerable.Range(0, n).Select(i => new AuctionSale.Find("media\\ladder\\é" + i, "DCBAS"[i % 5].ToString(), "Nom " + i)).ToList();
    var specials = Enumerable.Range(1, 200).Select(i => AuctionSale.Special((ulong)i * 7919, Wait(3 + i % 9))).ToList();
    Check(specials.Select((s, i) => s.Count == 3 && s.Finds.Distinct().Count() == s.Count && Enumerable.Range(1, s.Count).All(l => s.RankIndex(l) <= s.RankIndex(s.Count)) && s.NextPicture([]) == 0).All(x => x),
        "special sale: three lots at most, never the same twice, the best one last, nothing to make");
    var odd = 0;
    foreach (var s in specials)
        for (var k = 0; !s.IsOver; k++)
        {
            if (s.Phase == AuctionSale.Show) s.Open();
            else if (s.Phase == AuctionSale.Sold) s.GoOn();
            else if (s.CanRaise(400 - s.Spent, false)) s.RaiseBid(400 - s.Spent, false);
            else s.Leave();
            var mine = Enumerable.Range(1, s.Results.Count).Where(s.HasWon).Select(l => s.Finds[l - 1].Path);
            if (!GameState.Found(s.ToJson()).SequenceEqual(mine) || GameState.Won(s.ToJson()).Count > 0 || s.Spent > 400 || GameState.Coins(s.ToJson()) != -s.Spent || AuctionSale.FromJson(s.ToJson())!.ToJson() != s.ToJson()) odd++;
        }
    Check(odd == 0 && specials.All(s => s.Results.Count == s.Count) && specials.Any(s => s.Spent > 0), "special sale: what is bought is found, paid once, written and read back");
    var missed = specials.Select((_, i) => AuctionSale.Special((ulong)i * 31 + 1, Wait(5), 1000 + i)).ToList();
    foreach (var s in missed) s.Stop();
    var went = missed.Count(s => AuctionSale.HeldIn([sale.ToJson(), s.ToJson()]).Count == s.Results.Count(r => r.Buyer >= 0));
    var had1 = missed.First(s => s.Results.All(r => r.Buyer >= 0));
    var after1 = AuctionSale.HeldIn([had1.ToJson(), AuctionRansom.ToJson(had1.Finds[0].Path, 30)]);
    Check(missed.All(s => s.IsOver && s.Results.Count == 3 && s.Spent == 0 && s.Began >= 1000) && went == missed.Count && after1.Count == 2 && after1.All(h => h.Path != had1.Finds[0].Path) && GameState.Coins(AuctionRansom.ToJson("x", 30)) == -30,
        "special sale: missed, the collectors share the lots; a ransom takes one back");
    // An ordinary sale: a lot lost is with its buyer, one unsold or left behind with nobody, the lent one with neither.
    var plain = Enumerable.Range(1, 300).Select(i => AuctionSale.New((ulong)i * 104729, [("prêtée", "C")])).ToList();
    var wrong = 0;
    foreach (var (s, n) in plain.Select((s, n) => (s, n)))
    {
        for (var k = 0; k < 400 && !s.IsOver; k++)
        {
            if (s.Phase == AuctionSale.Show) { if (n % 3 == 0 && s.Lot == 4) s.Stop(); else s.Open(); }
            else if (s.Phase == AuctionSale.Sold) s.GoOn();
            else if (s.Lot == 2 && s.CanRaise(900, true)) s.RaiseBid(900, true);
            else s.Leave();
        }
        var left = s.Left(l => l == 1 ? "" : "lot" + l, l => l == 3 ? "Écrit" : "");
        var want = Enumerable.Range(2, 5).Where(l => l != s.LentLot && !s.HasWon(l)).ToList();
        if (!s.IsOver || !left.Select(x => x.Path).SequenceEqual(want.Select(l => "lot" + l))
            || !left.Zip(want).All(x => x.First.Rank == s.Rank(x.Second) && x.First.Who == (x.Second <= s.Results.Count ? s.Results[x.Second - 1].Buyer : AuctionSale.Nobody) && x.First.Title == s.Title(x.Second, x.Second == 3 ? "Écrit" : ""))) wrong++;
        var kept = left.Where(x => x.Who >= 0).ToList();
        if (AuctionSale.HeldIn([s.ToJson()], left).Count != kept.Count || (kept.Count > 0 && AuctionSale.HeldIn([s.ToJson(), AuctionRansom.ToJson(kept[0].Path, 30)], left).Any(h => h.Path == kept[0].Path))) wrong++;
    }
    Check(wrong == 0 && plain.Any(s => s.LentLot > 0) && plain.Any(s => s.HasWon(2)) && plain.Any(s => s.Results.Count == 3) && specials[0].Left(_ => "x", _ => "").Count == 0, $"auction: the lots lost are with their buyer or wait ({wrong})");
    Check(ConquestRun.FromJson(sale.ToJson()) is null && AuctionSale.FromJson(ConquestRun.New(1).ToJson()) is null && RogueRun.FromJson(sale.ToJson()) is null, "auction: never taken for another game");
}

// ---- Roguelike: the run engine (RogueRun + RogueFight, pure; the phone's .kt ports must behave the same) ----
{
    var t0 = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
    var fresh = RogueRun.New(0, 0, 42, new List<int>(), t0);
    Check(fresh.Phase == RogueRun.Fight && fresh.Room == 0 && fresh.Left == fresh.FightCount && fresh.Gold == RogueMath.StartGold
          && fresh.Skills[RogueMath.SkillPowerStrike] == 1, "rogue: a run starts in floor 1's first room with the start gold and the first skill");
    var again = RogueRun.FromJson(fresh.ToJson())!;
    Check(again.ToJson() == fresh.ToJson() && again.Next01() == RogueRun.FromJson(fresh.ToJson())!.Next01(),
        "rogue: a run reads back exactly from its JSON, random numbers included");
    Check(RogueRun.FromJson(LadderState.New(t0).ToJson()) is null, "rogue: an older game's state is not taken for a run");

    // A scripted player (4 clicks a second, half the pink zones, buys what it can, first choice, farms while green)
    // plays whole runs through RogueFight as the screens will.
    var farmDeaths = 0;
    (bool Won, int Floor, int FarmKills) Play(ulong seed)
    {
        var run = RogueRun.New(0, 0, seed, new List<int>(), t0);
        var combat = new RogueCombat();
        var events = new List<FightEvent>();
        var rng = new Random((int)seed);
        for (var guard = 0; guard < 400 && !run.Over; guard++)
        {
            if (run.Phase == RogueRun.Pick) { run.PickPassive(run.Offer[0]); continue; }
            if (run.Phase == RogueRun.Reward) { run.PickSkill(run.Offer[0]); continue; }
            if (run.Phase == RogueRun.Farm && run.GaugeLevel != 0) { run.LeaveFarm(); continue; }
            var fight = new RogueFight(run, combat, keepStacks: run.Room > 0);
            if (run.IsBoss) run.BossSeen();
            var farmKillsBefore = run.FarmKills;
            for (var t = 0.0; t < 3600 && !fight.Finished; t += 0.25)
            {
                events.Clear();
                fight.Tick(0.25, events);
                if (run.Phase == RogueRun.Farm && (run.FarmKills > farmKillsBefore + 50 || run.GaugeLevel != 0)) break;
                fight.Click(fight.ZoneOn && rng.NextDouble() < 0.5, events);
                foreach (var s in new[] { RogueMath.SkillPowerStrike, RogueMath.SkillFrenzy, RogueMath.SkillShield }) fight.UseSkill(s, events);
                if (run.Life < run.MaxLife * 0.9) fight.UseSkill(RogueMath.SkillSecondWind, events);
                var bought = false;
                foreach (var o in new[] { RogueRun.BuyLife, RogueRun.BuyClick }.Concat(Enumerable.Range(0, RogueMath.AlliesOpen(run.Floor)).Reverse()))
                    while (run.Buy(o)) bought = true;
                if (bought) fight.Refresh();
                if (events.Any(e => e.Kind == FightEvent.Died) && run.Phase == RogueRun.Farm) farmDeaths++;
            }
            if (run.Phase == RogueRun.Farm) run.LeaveFarm();
        }
        return (run.Phase == RogueRun.Won, run.Floor, run.FarmKills);
    }
    {
        // A fight left half-way (window closed) goes on with the enemy's health as it was, through the saved run.
        var half = RogueRun.New(0, 0, 5, new List<int>(), t0);
        var first = new RogueFight(half, new RogueCombat(), keepStacks: false);
        var ev = new List<FightEvent>();
        for (var i = 0; i < 3 && first.EnemyHealth > first.EnemyMax * 0.5; i++) first.Click(false, ev);
        var left = first.EnemyHealth;
        var reopened = new RogueFight(RogueRun.FromJson(half.ToJson())!, new RogueCombat(), keepStacks: false);
        Check(left < first.EnemyMax && Math.Abs(reopened.EnemyHealth - left) < 1e-6, $"rogue: a reopened fight keeps the enemy's health ({left} vs {reopened.EnemyHealth})");
    }
    {
        // Legendaries: any choice (a boss's reward, a passive pick) may hold one, 4 % of the time; kept with the run.
        var offered = 0;
        var offeredInPick = 0;
        RogueRun? withLegend = null, pickLegend = null;
        for (var seed = 1UL; seed <= 2000; seed++)
        {
            var r = RogueRun.New(0, 0, seed, new List<int>(), t0);
            r.Room = 2;
            r.FightWon();
            if (r.Offer.Any(RogueLegends.IsLegend)) { offered++; withLegend ??= r; }
            var q = RogueRun.New(0, 0, seed + 5000, new List<int>(), t0);
            q.FightWon(); // room 0: a passive pick
            if (q.Offer.Any(RogueLegends.IsLegend)) { offeredInPick++; pickLegend ??= q; }
        }
        Check(offered is > 40 and < 130 && withLegend is not null, $"legend: a boss's reward holds one about 4 % of the time ({offered}/2000)");
        Check(offeredInPick is > 40 and < 130 && pickLegend is not null, $"legend: a passive pick holds one about 4 % of the time ({offeredInPick}/2000)");
        var pl = pickLegend!.Offer.First(RogueLegends.IsLegend);
        var passivesBefore = pickLegend.Passives.Count;
        Check(pickLegend.PickPassive(pl) && pickLegend.Has(pl - RogueLegends.OfferBase) && pickLegend.Passives.Count == passivesBefore && pickLegend.Room == 1,
            "legend: taken from a passive pick, the run goes on to room 2");

        // Skills: 4 at most; once full, a boss only offers levels of the ones held.
        var cap = RogueRun.New(0, 0, 77, new List<int>(), t0);
        cap.Skills[RogueMath.SkillShield] = 1; cap.Skills[RogueMath.SkillOverdrive] = 2; cap.Skills[RogueMath.SkillCommand] = 1;
        var onlyHeld = true;
        for (var i = 0; i < 50; i++) foreach (var s in cap.SkillOffer()) if (cap.Skills[s] == 0) onlyHeld = false;
        cap.Phase = RogueRun.Reward; cap.Offer = new[] { RogueMath.SkillLoot };
        Check(cap.SkillsHeld == 4 && onlyHeld && !cap.PickSkill(RogueMath.SkillLoot), "skills: 4 at most, then only levels are offered");

        // Emballement doubles the auto-clicker, Butin triples a kill's gold, Contre-coup charges on 3 hits.
        var sk = RogueRun.New(0, 0, 78, new List<int>(), t0);
        sk.AutoLv = 3; sk.Skills[RogueMath.SkillOverdrive] = 1; sk.Skills[RogueMath.SkillCounter] = 1; sk.Skills[RogueMath.SkillLoot] = 1;
        var skf = new RogueFight(sk, new RogueCombat(), keepStacks: false);
        var ske = new List<FightEvent>();
        var plainAuto = 0; for (var i = 0; i < 40; i++) plainAuto += skf.AutoDue(0.25);
        skf.UseSkill(RogueMath.SkillOverdrive, ske);
        var fastAuto = 0; for (var i = 0; i < 20; i++) fastAuto += skf.AutoDue(0.25);
        Check(Math.Abs(fastAuto * 2 - plainAuto * 2 * 1.0) <= 4 && fastAuto >= plainAuto - 2, $"skills: Emballement doubles the auto-clicker ({plainAuto} in 10 s, {fastAuto} in 5 s)");
        for (var i = 0; i < 3; i++) skf.Combat.EnemyHit(0);
        Check(skf.Combat.CounterArmed && !skf.Combat.SkillReadyNow(RogueMath.SkillCounter), "skills: Contre-coup arms itself after 3 enemy hits (no button)");
        var goldBefore = sk.Gold;
        skf.UseSkill(RogueMath.SkillLoot, ske);
        skf.Combat.EnemyHp = 1e-9; skf.Click(false, ske);
        Check(Math.Abs(sk.Gold - goldBefore - 3 * sk.GoldEach) < 1e-6 * Math.Max(1, sk.GoldEach), $"skills: Butin gives ×3 gold on the next kill ({sk.Gold - goldBefore} vs {sk.GoldEach})");
        var pick = withLegend!.Offer.First(RogueLegends.IsLegend);
        var skillsBefore = withLegend.Skills.Sum();
        Check(withLegend.PickSkill(pick) && withLegend.Has(pick - RogueLegends.OfferBase) && withLegend.Skills.Sum() == skillsBefore && withLegend.Phase == RogueRun.Farm,
            "legend: picking it keeps it for the run (no skill learnt)");

        var leg = RogueRun.New(0, 0, 9, new List<int>(), t0);
        leg.Legends.AddRange(new[] { RogueLegends.Surcharge, RogueLegends.Phenix, RogueLegends.DoubleMain });
        leg.PhenixUsed = true; leg.Auto2X = 123; leg.Auto2Y = 456;
        var back = RogueRun.FromJson(leg.ToJson())!;
        Check(back.Legends.SequenceEqual(leg.Legends) && back.PhenixUsed && back.Auto2X == 123 && back.Auto2Y == 456, "legend: saved with the run");
        Check(Math.Abs(leg.AutoRateNow - 5.5) < 1e-9 && leg.Cost(RogueRun.BuyAuto) < double.PositiveInfinity, "legend: Surcharge gives 10 auto-clicker levels");
        leg.AutoLv = 19;
        Check(leg.AutoRateNow > RogueMath.AutoRateMax && leg.AutoRateNow <= RogueLegends.SurchargeRateMax, "legend: Surcharge raises the speed cap");

        var phoenix = RogueRun.New(0, 0, 11, new List<int>(), t0);
        phoenix.Legends.Add(RogueLegends.Phenix);
        var pf = new RogueFight(phoenix, new RogueCombat(), keepStacks: false);
        var pev = new List<FightEvent>();
        pf.Combat.Life = 0.0001;
        for (var t = 0; t < 400 && !pev.Any(e => e.Kind == FightEvent.Revived); t++) pf.Tick(0.25, pev);
        Check(phoenix.PhenixUsed && phoenix.Phase == RogueRun.Fight && phoenix.Life > phoenix.MaxLife * 0.4, "legend: Phénix brings the player back once");
        pf.Combat.Life = 0.0001;
        for (var t = 0; t < 400 && !pf.Finished; t++) pf.Tick(0.25, pev);
        Check(phoenix.Phase == RogueRun.Dead, "legend: only once per run");

        var midas = RogueRun.New(0, 0, 12, new List<int>(), t0);
        midas.Legends.Add(RogueLegends.Midas);
        var mf = new RogueFight(midas, new RogueCombat(), keepStacks: false);
        var gold0 = midas.Gold;
        var each = midas.GoldEach;
        mf.Combat.EnemyHp = 0.0001;
        mf.Click(false, new List<FightEvent>());
        Check(Math.Abs(midas.Gold - gold0 - 2 * each) < 1e-6, "legend: Midas doubles the gold of a quick kill");

        var spots = RogueRun.New(0, 0, 13, new List<int>(), t0);
        spots.Legends.Add(RogueLegends.DoubleMain);
        var sf = new RogueFight(spots, new RogueCombat(), keepStacks: false);
        Check(sf.AutoSpots((10, 20)).Count == 2 && sf.AutoSpots(null)[1] == (spots.Auto2X, spots.Auto2Y), "legend: Double main clicks at a second spot");
    }
    {
        // Statistics: counted as the fight goes, saved with the run, kept in the history of the next run.
        var st = RogueRun.New(0, 0, 21, new List<int>(), t0);
        var sf = new RogueFight(st, new RogueCombat(), keepStacks: false);
        var sev = new List<FightEvent>();
        for (var t = 0; t < 2400 && !sf.Finished; t++) { sf.Tick(0.25, sev); sf.Click(sf.ZoneOn, sev); if (t % 3 == 0) sf.Click(false, sev, auto: true); }
        var row = st.Stats[1];
        var damage = row[RogueStats.ClickDmg] + row[RogueStats.AutoDmg] + row[RogueStats.AllyDmg] + row[RogueStats.OtherDmg];
        Check(sf.Finished && row[RogueStats.Time] > 0 && row[RogueStats.Clicks] > 0 && row[RogueStats.AutoClicks] > 0 && row[RogueStats.Kills] > 0
              && row[RogueStats.Gold] > 0 && Math.Abs(damage - sf.Combat.Dealt) < 1e-6 * Math.Max(1, damage) && row[RogueStats.ClickLv] == st.ClickLv
              && row[RogueStats.MaxLife] == st.MaxLife,
            $"stats: a fight's damage by source adds up to what was dealt ({damage} vs {sf.Combat.Dealt}), kills, gold, build");
        var stBack = RogueRun.FromJson(st.ToJson())!;
        Check(stBack.Stats[1].SequenceEqual(row), "stats: saved with the run");
        st.Died();
        var nextRun = st.Next(t0);
        var afterBack = RogueRun.FromJson(nextRun.ToJson())!;
        Check(afterBack.History.Count == 1 && afterBack.History[0].Stats[1].SequenceEqual(row) && afterBack.Stats[1].All(v => v == 0),
            "stats: a finished run goes into the next run's history");
    }
    var games = Enumerable.Range(1, 12).Select(s => Play((ulong)s)).ToList();
    Check(farmDeaths == 0, "rogue: nobody dies on a farm");
    Check(games.Count(g => g.Floor >= 4) >= 6,
        $"rogue: a scripted active player gets past the first floors (floors reached: {string.Join(" ", games.Select(g => g.Won ? "W" : g.Floor.ToString()))})");

    // The farm while away: allies alone, never hurt, healing and Menace per kill; nothing else moves while away.
    var farm = RogueRun.New(0, 0, 7, new List<int>(), t0);
    farm.Owned[0] = 40; farm.Phase = RogueRun.Farm; farm.Life = farm.MaxLife / 2;
    var kills = farm.CatchUp(t0.AddHours(2));
    Check(kills > 0 && farm.FarmKills == kills && farm.Life > farm.MaxLife / 2 && farm.AsOf == t0.AddHours(2),
        $"rogue: away on a farm, the allies kill ({kills} in 2 h), heal and raise the Menace (x{farm.Menace:0.00})");
    var paused = RogueRun.New(0, 0, 7, new List<int>(), t0);
    var before = paused.ToJson();
    paused.CatchUp(t0.AddHours(5));
    Check(paused.Left == paused.FightCount && paused.Life == paused.MaxLife && paused.Gold == RogueMath.StartGold,
        "rogue: a fight waits while nobody plays (only the farm runs away)");
    var next = RogueRun.New(2, 3, 9, new List<int> { 4, 15, 2 }, t0);
    next.Phase = RogueRun.Won;
    var after = next.Next(t0);
    Check(after.Palier == 3 && after.RunIndex == 4 && after.Reached.Take(3).SequenceEqual(new[] { 4, 15, 2 }) && after.Floor == 1,
        "rogue: after a win the next run is one palier up, and the gallery's record is kept");
}

// ---- Ladder: the game's arithmetic (LadderMath, pure; the phone's LadderMath.kt must give the same numbers) ----
{
    Check(LadderMath.Cost(0, 0) == 15 && LadderMath.Cost(1, 0) == 150 && Math.Abs(LadderMath.Cost(0, 1) - 17.25) < 1e-9
          && LadderMath.Output(0) == 0.5 && LadderMath.Output(2) == 50, "ladder: costs x1.15 per unit owned, each tool x10 in cost and output");
    var t0 = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    var idle = LadderState.New(t0);
    LadderMath.Advance(idle, 0, 10);
    Check(Math.Abs(idle.Balance - 10) < 1e-9 && idle.AsOf == t0.AddSeconds(10), "ladder: base income 1 per second, AsOf moves with the time played");
    var fresh = LadderState.New(t0);
    Check(!LadderMath.Ready(fresh, 15, true, 5, 4) && !LadderMath.Ready(fresh, 15, false, 5, 5) && !LadderMath.Ready(fresh, 14, true, 5, 5)
          && LadderMath.Ready(fresh, 15, true, 5, 5) && LadderMath.Ready(idle, 0, false, 0, 0),
        "ladder: a new game waits for its 15 stages, first picture and 5 tools with icons; one under way never waits again");
    LadderMath.Wait(fresh, t0.AddHours(3));
    LadderMath.CatchUp(fresh, 5, t0.AddHours(3));
    Check(fresh.Balance == 0 && fresh.Earned == 0, "ladder: the time spent preparing is not played");
    var one = LadderState.New(t0);
    var bought = LadderMath.Advance(one, 5, 20);
    Check(bought == 1 && one.OwnedOf(0) == 1 && Math.Abs(one.Balance - (20 - 15 + 5 * 0.5)) < 1e-9,
        "ladder: auto-buy takes the first tool the second it is affordable (15 s), its output counts from then");
    var whole = LadderState.New(t0);
    LadderMath.Advance(whole, 5, 3600);
    var steps = LadderState.New(t0);
    for (var i = 0; i < 18000; i++) LadderMath.Advance(steps, 5, 0.2);
    Check(whole.Owned.SequenceEqual(steps.Owned) && Math.Abs(whole.Earned - steps.Earned) / whole.Earned < 1e-9,
        $"ladder: one hour in one step = the same hour in 0.2 s ticks (earned {LadderMath.Format(whole.Earned)}, owned {string.Join(",", whole.Owned)})");
    var cheapest = LadderMath.Cheapest(whole, 5);
    Check(Enumerable.Range(0, 5).All(i => LadderMath.Cost(i, whole.OwnedOf(i)) >= cheapest.Cost), "ladder: the next purchase is the cheapest one");
    var away = LadderState.New(t0);
    Check(Math.Abs(LadderMath.CatchUp(away, 5, t0.AddDays(3)) - LadderMath.OfflineCap) < 1e-6 && away.AsOf == t0.AddDays(3),
        "ladder: offline progress counts 24 h at most");
    var ahead = LadderState.New(t0.AddHours(1));
    Check(LadderMath.CatchUp(ahead, 5, t0) == 0 && ahead.Balance == 0, "ladder: a clock behind the state's time plays nothing");
    // Two devices open the same synced state at the same moment: the same result, byte for byte.
    var json = whole.ToJson();
    var pc = LadderState.FromJson(json, t0);
    var phone = LadderState.FromJson(json, t0);
    LadderMath.CatchUp(pc, 5, whole.AsOf.AddMinutes(30));
    LadderMath.CatchUp(phone, 5, whole.AsOf.AddMinutes(30));
    Check(pc.ToJson() == phone.ToJson() && LadderState.FromJson(json, t0).ToJson() == json, "ladder: same state + same time = same result; JSON reads back as written");
    Check(LadderState.FromJson("{broken", t0).Balance == 0 && LadderState.FromJson(null, t0).AsOf == t0, "ladder: an unreadable state starts afresh");
    var stage = LadderState.New(t0);
    Check(LadderMath.StageReached(stage) == 1, "ladder: stage 1 at once");
    stage.RoundEarned = LadderMath.Threshold(0, 5);
    Check(LadderMath.StageReached(stage) == 5 && LadderMath.Threshold(1, 5) == LadderMath.Threshold(0, 5) * LadderMath.RoundStep, "ladder: stages by round earnings, each round harder");
    Check(LadderMath.ShownStage(stage, new HashSet<int> { 1, 2, 4, 5 }) == 2 && LadderMath.NextPictureToMake(stage, new HashSet<int> { 1, 2, 4, 5 }) == 3,
        "ladder: a picture shows only with the whole chain before it; the missing link is made first");
    stage.RoundEarned = LadderMath.Threshold(0, LadderMath.Stages) * 1.21;
    stage.Balance = 1234;
    Check(!LadderMath.RoundComplete(stage, false) && LadderMath.RoundComplete(stage, true), "ladder: a round ends when its last stage is reached and its picture is there");
    var gain = LadderMath.CloseRound(stage);
    Check(gain == 11 && stage.Memoire == 11 && stage.Round == 1 && stage.RoundEarned == 0 && stage.Balance == 1234
          && Math.Abs(LadderMath.Multiplier(stage) - 1.22) < 1e-9 && LadderMath.TiersWanted(stage) == 2,
        "ladder: closing a round gives Mémoire (x income), keeps the score and tools, asks for a new tier of tools");
    var clicked = LadderState.New(t0);
    Check(LadderMath.Click(clicked, 0) == 1.05 && clicked.Clicks == 1, "ladder: a click adds 1 + 5 % of the income per second");
    var stagesAnswer = "```json\n{\"scene\":\"Studio shot.\",\"stages\":[" + string.Join(",", Enumerable.Range(1, 16).Select(i => $"{{\"name\":\"Étape {i}\",\"picture\":\"Thing {i}.\"}}")) + "]}\n```";
    var parsedStages = LadderPrompts.ParseStages(stagesAnswer);
    Check(parsedStages is { Count: 15 } && parsedStages[0].Picture == "Thing 1. Studio shot." && parsedStages[14].Name == "Étape 15",
        "ladder: 15 stages read from a fenced answer, the scene put in stage 1");
    Check(LadderPrompts.ParseStages("{\"stages\":[{\"name\":\"a\",\"picture\":\"b\"}]}") is null && LadderPrompts.ParseStages("no json") is null, "ladder: a short or missing answer is refused");
    var storyAnswer = "{\"stories\":[{\"setting\":\"s1\",\"steps\":[\"a\",\"b\",\"c\"]},{\"setting\":\"s2\",\"steps\":[\"d\",\"e\"]},{\"setting\":\"x\",\"steps\":[\"only\"]}]}";
    var story0 = LadderPrompts.ParseStory(storyAnswer, 0);
    var story1 = LadderPrompts.ParseStory(storyAnswer, 1);
    var story2 = LadderPrompts.ParseStory(storyAnswer, 2);
    Check(story0 is { Setting: "s1", Steps.Count: 3 } && story1 is { Setting: "s2" } && story2 is { Setting: "s1" }
          && LadderPrompts.ParseStory("{\"stories\":[]}", 0) is { Steps.Count: 0 } && LadderPrompts.ParseStory("nope", 0) is null,
        "ladder: stories are taken in turn, run after run; none = the usual stages; unreadable = asked again");
    Check(LadderPrompts.StoryBeat(story0!, 1).StartsWith("exactly step 1") && LadderPrompts.StoryBeat(story0!, 11).StartsWith("just after step 2")
          && LadderPrompts.StoryBeat(story0!, 15).StartsWith("exactly step 3") && LadderPrompts.StoryBeat(story0!, 4).StartsWith("just after step 1") && LadderPrompts.StoryBeat(story0!, 7).StartsWith("halfway from step 1")
          && LadderPrompts.StoryBeat(story0!, 14).StartsWith("almost at step 3"),
        "ladder: a story's steps are spread over the 15 floors, slow first and fast at the end, the last one only at floor 15");
    var full = LadderCriteria.Join(" une sorcière ", [("pas de sourire", "souriante"), ("seul", ""), ("nuit → noire", "aube")]);
    var split = LadderCriteria.Split(full);
    Check(split.Subject == "une sorcière" && split.Criteria.SequenceEqual([("pas de sourire", "souriante"), ("nuit - noire", "aube")])
          && LadderCriteria.Join(split.Subject, split.Criteria) == full && LadderCriteria.Line(full) == "une sorcière · pas de sourire → souriante · nuit - noire → aube"
          && LadderCriteria.Split("un gâteau, du biscuit → à la pièce montée") is { Subject: "un gâteau, du biscuit → à la pièce montée", Criteria.Count: 0 },
        "ladder: the criteria are kept in the subject and read back; a row without both ends is left out; a plain sentence stays whole");
    var person = LadderCriteria.PersonOf(["", "35 ans", "", "", "longue tresse"], "cicatrice,\nsourcils épais");
    var who = LadderCriteria.Join("une sorcière", [("a", "b")], person);
    var parts = LadderCriteria.PersonParts(LadderCriteria.People(who)[0]);
    Check(LadderCriteria.People(who)[0] == "35 ans, longue tresse, cicatrice, sourcils épais" && parts.Traits[1] == "35 ans" && parts.Traits[4] == "longue tresse" && parts.Traits.Count(t => t.Length > 0) == 2
          && parts.Own == "cicatrice, sourcils épais" && LadderCriteria.Split(who) is { Subject: "une sorcière", Criteria.Count: 1 } && LadderCriteria.People(full).Count == 0
          && LadderCriteria.People(LadderCriteria.Join("x", [], "17 ans, une femme", "9 ans", "118 ans, 25 ans")).SequenceEqual(["une femme", "118 ans, 25 ans"])
          && !LadderPrompts.RunStagesQuestion(who, 0).Contains("longue tresse") && LadderPrompts.RunStagesQuestion(who, 0).Contains("starts with \"This person\"") && !LadderPrompts.RunStagesQuestion(full, 0).Contains("written elsewhere")
          && LadderCriteria.PersonKinds.SelectMany(k => k.Choices).Distinct().Count() == LadderCriteria.PersonKinds.Sum(k => k.Choices.Length),
        "ladder: the person is kept in the subject and read back; the AI that writes the floors never sees it; left empty, nothing is said about it");
    var duo = LadderCriteria.Join("deux rivales", [], "une femme, 35 ans", "un homme, chauve");
    var trio = LadderCriteria.Join("trois rivales", [], "a", "b", "c", "de trop");
    var stagesOnly = "\"stages\":[" + string.Join(",", Enumerable.Range(1, 15).Select(i => $"{{\"name\":\"N{i}\",\"picture\":\"Thing {i}.\"}}")) + "]}";
    var both = LadderPrompts.ParseRunStages("{" + stagesOnly, 0, 0, duo);
    Check(LadderCriteria.People(duo).SequenceEqual(["une femme, 35 ans", "un homme, chauve"]) && LadderPrompts.RunStagesQuestion(duo, 0).Contains("starts with \"They\"") && !LadderPrompts.StoryStagesQuestion(duo, story0!, 0).Contains("chauve")
          && both![0].Picture.Contains("On the left, une femme, 35 ans. On the right, un homme, chauve. Scene: Thing 1.")
          && Enumerable.Range(1, 15).All(s => LadderPrompts.RunPicturePrompt(both[s - 1].Picture, 3, s) is var p && !p.Contains("behind.") && !p.Contains("very close") && p.Contains("every face visible. Exactly two"))
          && LadderPrompts.ParseRunStages("{" + stagesOnly, 0, 0, trio)![0].Picture.Contains("three grown adults of about the same height, all clearly seen, their looks never mixed. On the left, a. In the middle, b. On the right, c. Scene: Thing 1."),
        "ladder: several people each keep their side in every picture, and no framing hides one of them");
    var asked = LadderPrompts.RunStagesQuestion(full, 0);
    Check(asked.Contains("from \"pas de sourire\" to \"souriante\"") && asked.Contains("six short English phrases") && asked.Contains("\"evolution\":[{\"about\":\"pas de sourire → souriante\",\"start\"")
          && !LadderPrompts.StoryQuestion(full).Contains("souriante") && !LadderPrompts.RunStagesQuestion("une sorcière", 0).Contains("evolution"),
        "ladder: the stages question asks for each criterion's states apart from the floors, and says nothing of it without any");
    var evolvedAnswer = "{\"stages\":[" + string.Join(",", Enumerable.Range(1, 15).Select(i => $"{{\"name\":\"N{i}\",\"picture\":\"Thing {i}.\"}}")) + "],\"evolution\":[{\"start\":\"s1\",\"faint\":\"s2\",\"halfway\":\"s3\",\"closer\":\"s4\",\"almost\":\"s5\",\"end\":\"s6.\"}]}";
    var evolved = LadderPrompts.ParseRunStages(evolvedAnswer, 0, 0, LadderCriteria.Join("x", [("a", "b")], "35 ans"));
    Check(evolved is { Count: 15 } && evolved.Select(s => s.Picture).SequenceEqual(Enumerable.Range(1, 15).Select(i => $"One grown adult, 35 ans. Scene: Thing {i}. " + new[] { "s1", "s2", "s3", "s4", "s5", "s6." }[LadderPrompts.CriteriaState(i)]))
          && evolved[13].Picture.EndsWith("s5") && LadderPrompts.ParseRunStages(evolvedAnswer, 0, 0, LadderCriteria.Join("x", [("a", "b"), ("c", "d")])) is null,
        "ladder: what evolves is said in every floor's picture, its end at floor 15 only; an answer without it is refused");
    var twoSubject = LadderCriteria.Join("Tracer d'Overwatch, toujours plus forte", [("a", "b"), ("c", "d")]);
    var twoNamed = LadderPrompts.WithNamed(twoSubject, "{\"names\":[\"Tracer from Overwatch\",\"Nobody\"]}");
    Check(LadderCriteria.People(twoNamed).SequenceEqual(["personnage : Tracer from Overwatch"]) && LadderCriteria.Split(twoNamed).Criteria.Count == 2 && LadderPrompts.WithNamed(duo, "{\"names\":[\"deux\"]}") == duo && LadderPrompts.WithNamed("une sorcière", "{\"names\":[]}") == "une sorcière",
        "ladder: a character named in the sentence becomes its person; a described one stays, an invented one is left out");
    var oneState = "{\"start\":\"s1\",\"faint\":\"s2\",\"halfway\":\"s3\",\"closer\":\"s4\",\"almost\":\"s5\",\"end\":\"s6\"}";
    var twoAnswer = "{\"scene\":\"photo\",\"evolution\":[" + oneState + "," + oneState + "],@" + stagesOnly;
    var together = LadderPrompts.ParseRunStages(twoAnswer.Replace("@", "\"together\":" + oneState.Replace(":\"s", ":\"both") + ","), 0, 0, twoNamed);
    var twoAsked = LadderPrompts.RunStagesQuestion(twoSubject, 0);
    Check(twoAsked.Contains("ADD UP") && twoAsked.Contains("\"together\":{\"start\"") && !LadderPrompts.RunStagesQuestion(who, 0).Contains("\"together\"") && LadderPrompts.ParseRunStages(twoAnswer.Replace("@", ""), 0, 0, twoSubject) is null
          && together![0].Picture == "Tracer from Overwatch, an adult, instantly recognizable, with the true gender, face and hair of this character. Scene: Thing 1. both1. Look: photo" && together[14].Picture.Contains("both6") && !together[14].Picture.Contains(". s6"),
        "ladder: several criteria are said in one sentence that adds them up, never one after the other; an answer without it is refused");
    var played = LadderCriteria.PersonOf(["une femme"], "gants noirs", "Tracer, d'Overwatch");
    var playedIn = LadderCriteria.Join("x", [], played);
    var stagesOfPerson = "{" + stagesOnly.Replace("Thing 1.", "This person waits, this person’s hat.");
    var tracer = LadderPrompts.ParseRunStages(stagesOfPerson, 0, 0, playedIn)![0].Picture;
    Check(LadderCriteria.CharacterOf(LadderCriteria.People(playedIn)[0]) == "Tracer d'Overwatch" && LadderCriteria.PersonParts(played) is { Own: "gants noirs", Traits: ["une femme", ..] } && LadderCriteria.CharacterOf("une femme, x") == ""
          && tracer == "Tracer from Overwatch (Tracer d'Overwatch), an adult, instantly recognizable, with the true gender, face and hair of this character, une femme, gants noirs. Scene: Tracer from Overwatch waits, Tracer from Overwatch’s hat."
          && LadderPrompts.ParseRunStages(stagesOfPerson, 0, 0, LadderCriteria.Join("x", [], "une femme"))![0].Picture.Contains("This person waits")
          && Enumerable.Range(1, 15).All(s => LadderPrompts.RunPicturePrompt(tracer, 3, s) is var p && p.IndexOf("face", StringComparison.Ordinal) < p.IndexOf("Tracer", StringComparison.Ordinal)),
        "ladder: a known character is said by name in the whole picture, « this person » never left; a described one is not");
    var lora = new ImageStyle { Name = "Mon Style" };
    Check(StyleMatch.Called(LadderCriteria.Named(LadderCriteria.Join("x", [], LadderCriteria.PersonOf([], "", "mon style"))), [lora]).Count == 1
          && StyleMatch.Called(LadderPrompts.RunPicturePrompt(LadderPrompts.ParseRunStages(stagesOfPerson, 0, 0, LadderCriteria.Join("x", [], LadderCriteria.PersonOf([], "", "mon style")))![0].Picture, 0, 1), [lora]).Count == 1,
        "ladder: a style named as the character is used");
    Check(Enumerable.Range(1, 15).Select(LadderPrompts.RankOf).SequenceEqual([0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4])
          && Enumerable.Range(0, 50).All(r => Enumerable.Range(1, 15).Select(s => LadderPrompts.FramingOf(r, s)).Distinct().Count() == 15 && Enumerable.Range(1, 15).Select(s => LadderPrompts.PostureOf(r, s)).Distinct().Count() == 15
                                              && Enumerable.Range(1, 15).All(s => LadderPrompts.FramingOf(r, s).StartsWith("wide", StringComparison.Ordinal) == s >= 10)),
        "ladder: five ranks of three floors, never twice the same camera nor posture in a run, always wide on the richest");
    var toolsAnswer = "Here: {\"currency\":\"Miettes\",\"tools\":[{\"name\":\"Cuillère\",\"icon\":\"a spoon\"},{\"name\":\"cuillère\",\"icon\":\"x\"}," +
                      string.Join(",", Enumerable.Range(2, 5).Select(i => $"{{\"name\":\"Outil {i}\",\"icon\":\"tool {i}\"}}")) + ",]}";
    var parsedTools = LadderPrompts.ParseTools(toolsAnswer);
    Check(parsedTools is { } pt && pt.Tools.Count == LadderMath.TierSize && pt.Currency == "Miettes" && pt.Tools.Count(t => t.Name.Equals("cuillère", StringComparison.OrdinalIgnoreCase)) == 1,
        "ladder: a tier of tools read (repeats dropped, trailing comma tolerated) with the proposed currency");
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

Check(Throws<InvalidOperationException>(() => new LadderRepository(new SqliteConnectionFactory()).StartGame("a", "b", "c", LadderState.New(DateTime.UtcNow)))
      && Throws<InvalidOperationException>(() => LadderRepository.StorePicture(markerBytes)) && new LadderRepository(new SqliteConnectionFactory()).Current() is null
      && Throws<InvalidOperationException>(() => new LadderRepository(new SqliteConnectionFactory()).SavePreset("a", "b", "c", "")),
    "default mode: the Ladder writes nothing outside a profile slot");

// ---- Transition steps: a database from before the step dates gets CreatedAt / DoneAt; ticking records the day ----
{
    var factory = new SqliteConnectionFactory();
    new SchemaInitializer(factory).EnsureCreated();
    using (var c = factory.CreateOpenConnection())
    {
        Exec(c, "DROP TABLE IF EXISTS TransitionStep; CREATE TABLE TransitionStep (Id INTEGER PRIMARY KEY AUTOINCREMENT, TransitionId INTEGER NOT NULL, " +
                "Text TEXT NOT NULL, IsDone INTEGER NOT NULL DEFAULT 0, SortOrder INTEGER NOT NULL DEFAULT 0, DeletedAt TEXT); " +
                "INSERT INTO TransitionStep (TransitionId, Text, IsDone, SortOrder) VALUES (424242, $v, 1, 0);", "ancienne étape");
    }
    new SchemaInitializer(factory).EnsureCreated();
    new SchemaInitializer(factory).EnsureCreated(); // twice: the upgrade is idempotent
    using (var c = factory.CreateOpenConnection())
        Check(Scalar(c, "SELECT COUNT(*) FROM pragma_table_info('TransitionStep') WHERE name IN ('CreatedAt', 'DoneAt')") is 2L,
            "étapes : une ancienne base reçoit CreatedAt et DoneAt");
    var steps = new TransitionStepRepository(factory);
    var old = steps.GetByTransition(424242).Single();
    Check(old.IsDone && old.CreatedAt is null && old.DoneAt is null, "étapes : une étape d'avant garde des dates inconnues (null)");
    var id = steps.Add(new TransitionStep { TransitionId = 424242, Text = "nouvelle", SortOrder = 1 });
    var added = steps.GetByTransition(424242).Single(s => s.Id == id);
    Check(added.CreatedAt?.Date == DateTime.Today && added.DoneAt is null, "étapes : une étape ajoutée note son jour d'ajout");
    steps.SetDone(id, true);
    Check(steps.GetByTransition(424242).Single(s => s.Id == id).DoneAt?.Date == DateTime.Today, "étapes : cochée, elle note le jour fait");
    steps.SetDoneAt(id, new DateTime(2026, 3, 4, 15, 0, 0));
    using (var c = factory.CreateOpenConnection())
        Check(Scalar(c, $"SELECT DoneAt FROM TransitionStep WHERE Id = {id}") as string == "2026-03-04T00:00:00.0000000",
            "étapes : la date changée à la main s'écrit au format du téléphone");
    steps.SetDone(id, false);
    Check(steps.GetByTransition(424242).Single(s => s.Id == id).DoneAt is null, "étapes : décochée, la date est effacée");
    using (var c = factory.CreateOpenConnection()) Exec(c, "DELETE FROM TransitionStep WHERE TransitionId = 424242 OR Text = $v;", "ancienne étape");
}

// ---- « Blind test »: the points, the draw, the titles offered (same cases as the phone, BlindTestTest) ----
{
    BlindSong[] songs =
    [
        new(1, "Marée basse", "Léna Orval"), new(2, "Marcher la nuit", "Les Persiennes"), new(3, "Le marchand de brume", "Atelier Nord"),
        new(4, "Cauchemar", "Tom Velin"), new(5, "Rue des Lampions", "Lena Orval feat. Tom Velin"), new(6, "Vent d'ouest", "Marc Aubin"),
    ];
    BlindRound Round(bool artistCounts, params BlindSong?[] answers)
    {
        var r = new BlindRound(songs[0], artistCounts);
        foreach (var a in answers) r.Answer(a);
        return r;
    }
    var again = new BlindSong(99, "marée BASSE", "Léna Orval");
    Check(Enumerable.Range(0, 5).All(step => Round(true, [.. Enumerable.Repeat<BlindSong?>(null, step), again]) is { Done: true } r
          && r.Points == BlindTest.Points[step] && r.ResultText == $"Trouvé en {BlindTest.Steps[step]} s : {BlindTest.Points[step]} points"), "blind test : 10, 8, 6, 4, 2 points, un autre fichier du même morceau compte");
    Check(Round(true, null, songs[4]) is { Done: false, Points: 0, Step: 2, ArtistFound: true }, "blind test : bon artiste (invité et accents à part), on cherche encore");
    Check(Round(true, null, songs[4], null, null, songs[4]) is { Done: true, Points: 4, ResultText: "Bon artiste : 4 points" }, "blind test : l'artiste seul garde la moitié de son moment");
    Check(Round(true, songs[4], null, null, null, songs[0]) is { Points: 5, ShortText: "bon artiste" }, "blind test : trouvé tard, le mieux des deux");
    Check(Round(true, songs[1], null, null, null, null, songs[0]) is { Done: true, FoundAt: null, Points: 0, ResultText: "Pas trouvé" }, "blind test : cinq essais, puis c'est fini");
    Check(Round(false, songs[4]) is { ArtistFound: false }, "blind test : un seul artiste, le nommer ne vaut rien");
    var nobody = new BlindRound(new BlindSong(7, "a", ""), true);
    nobody.Answer(new BlindSong(8, "b", ""));
    Check(!nobody.ArtistFound, "blind test : deux morceaux sans artiste n'ont pas le même");

    var many = Enumerable.Range(1, 40).Select(i => new BlindSong(i, $"t{i}", "a")).ToList();
    var drawn = BlindTest.Draw(many, new Random(1), s => s.Id <= 6);
    Check(drawn.Take(6).Select(s => s.Id).Order().SequenceEqual(Enumerable.Range(1, 6)) && drawn.Select(s => s.Id).Order().SequenceEqual(Enumerable.Range(1, 40)), "blind test : les préférés d'abord, chacun une fois");
    Check(Enumerable.Range(0, 20).Select(i => BlindTest.Draw(many, new Random(i))[0].Id).Distinct().Count() > 5, "blind test : au hasard");
    Check(BlindTest.Pool([new(1, "x", "y"), new(2, "X", "ÿ"), new(3, " ", "y"), new(4, "long", "y", 20), new(5, "court", "y", 19)]).Select(s => s.Id).SequenceEqual([1, 4]), "blind test : ni doublon, ni sans titre, ni trop court");
    Check(BlindTest.StartAt(200, false, 0) == 50 && BlindTest.StartAt(200, false, 1) == 100 && BlindTest.StartAt(20, false, 1) == 5 && BlindTest.StartAt(10, false, 1) == 0
          && BlindTest.StartAt(200, true, 0) == 0 && BlindTest.StartAt(200, true, 1) == 185 && BlindTest.StartAt(10, true, 1) == 0, "blind test : l'extrait part dans le morceau, n'importe où en difficile");
    bool Same((string Title, string Artist, string OtherTitle, string OtherArtist) p) => new BlindSong(1, p.Title, p.Artist).SameTitle(new(2, p.OtherTitle, p.OtherArtist)) && new BlindSong(2, p.OtherTitle, p.OtherArtist).SameTitle(new(1, p.Title, p.Artist));
    (string, string, string, string)[] same = [("Numb", "Linkin Park", "Numb", "Nightcore"), ("Heroes (2017 Remaster)", "David Bowie", "[Nightcore] Heroes", "Nightcore"), ("Life On Mars_", "David Bowie", "Life on Mars?", "AURORA"), ("Artiste X - Numb - Album Y", "", "Numb", "Artiste X"), ("Fleuve - Remastered 2011", "A", "Fleuve (Live at Brixton)", "A"), ("Fleuve official video", "A", "Fleuve feat. Z", "B")];
    (string, string, string, string)[] others = [("Fleuve - Humbug", "A", "Orage - Humbug", "A"), ("Zed - Orage lyrics", "", "Zed - Fleuve lyrics", ""), ("Song 2", "A", "Song 3", "A"), ("???", "A", "!!!", "A"), ("Film OST 4 - 3.14", "A", "Film OST 4 - Clutch", "A")];
    Check(same.All(Same), "blind test : même titre, autre artiste ou autre version : bonne réponse");
    Check(!others.Any(Same), "blind test : deux titres différents restent différents");
    Check(BlindTest.Pool([new(1, "Fleuve", "A"), new(2, "Fleuve (Live)", "A"), new(3, "Fleuve", "B")]).Select(s => s.Id).SequenceEqual([1, 3]), "blind test : une seule version de chaque morceau");
    Check(string.Join(",", new[] { "dont stop", "don't", "queue stop", "stop queue" }.Select(t => BlindTest.Suggest([new(1, "Don't Stop!", "La Queue")], t, 5).Count)) == "1,1,1,1", "blind test : ponctuation à part, titre et artiste ensemble");

    var game = new BlindTestGame(Enumerable.Range(1, 12).Select(i => new BlindSong(i, $"t{i}", $"a{i}")).ToList(), true);
    game.Next();
    Check(game.Rounds.Count == 10 && game.Index == 0, "blind test : pas de morceau suivant sans réponse");
    game.Replace();
    Check(game.Current!.Song.Id == 11, "blind test : un morceau illisible est remplacé");
    game.Replace(); game.Replace();
    Check(game.Rounds.Count == 9 && game.MaxScore == 90, "blind test : sans remplaçant, un morceau de moins");
    while (game.Current is { } r) { r.Answer(r.Song); game.Replace(); game.Next(); }
    Check(game.Over && game.Score == 90 && game.Played.Count() == 9, "blind test : une partie jusqu'au bout");

    string Ids(string typed, int max = 9) => string.Join(",", BlindTest.Suggest(songs, typed, max).Select(s => s.Id));
    Check(Ids("mar") == "2,1,3,4,6" && Ids("MAREE") == "1" && Ids("mar", 2) == "2,1" && Ids("  ") == "" && Ids("zzz") == "", "blind test : les titres proposés, dans l'ordre");
    Check(BlindTest.Suggest([.. songs, new(20, "Marcher la nuit", "Les Persiennes")], "marcher", 9).Count == 1 && BlindTest.Suggest(songs, "mar", 1, s => s.Id == 2)[0].Id == 1, "blind test : chaque morceau une fois, sauf ceux déjà essayés");
    BlindSong[] byArtist = [.. Enumerable.Range(1, 4).Select(i => new BlindSong(i, $"t{i}", i == 1 ? "Léna Orval feat. X" : "Léna Orval")), .. Enumerable.Range(5, 5).Select(i => new BlindSong(i, $"t{i}", "Tom Velin")), new(20, "z", "Seul"), new(21, "z", "")];
    Check(BlindTest.Artists(byArtist, "", 9).SequenceEqual([("Tom Velin", 5), ("Léna Orval", 4)]) && BlindTest.Artists(byArtist, "LENA", 9).Single().Name == "Léna Orval", "blind test : les artistes qui ont assez de morceaux");
    Check(BlindTest.PoolText(6) == "6 morceaux : la partie en aura 6." && BlindTest.PoolText(38) == "38 morceaux : la partie en tire 10 au hasard.", "blind test : la phrase de l'écran de départ");
    BlindTestResult[] results = [new(DateTime.Now, "", false, 10, 40), new(DateTime.Now, "", false, 10, 62), new(DateTime.Now, "", true, 10, 80), new(DateTime.Now, "", false, 9, 90)];
    Check(BlindTest.Record(results, "", false, 10) == 62 && BlindTest.Record(results, "", true, 10) == 80 && BlindTest.Record(results, "mood:Nuit", false, 10) is null, "blind test : un record par choix, par mode et par nombre de morceaux");
}

// ---- « Séance de croquis »: which pictures come (SketchDraw), the time of each (SketchTimer) ----
{
    var seen = new Dictionary<int, DateTime>
    {
        [1] = new(2026, 12, 20, 10, 0, 0), [2] = new(2026, 12, 1, 10, 0, 0), [3] = new(2026, 12, 20, 18, 0, 0), [4] = new(2026, 11, 5, 9, 0, 0),
    };
    List<int> Pick(int count, int seed, int images = 6) => SketchDraw.Pick(Enumerable.Range(1, images), i => seen.TryGetValue(i, out var at) ? at : null, count, new Random(seed));
    var seeds = Enumerable.Range(0, 60).ToList();
    Check(seeds.All(s => Pick(2, s).Order().SequenceEqual([5, 6]) && Pick(3, s).Order().SequenceEqual([4, 5, 6]) && Pick(4, s).Order().SequenceEqual([2, 4, 5, 6])),
        "croquis : les images jamais vues d'abord, puis les plus anciennes");
    Check(seeds.Select(s => Pick(5, s).Except([2, 4, 5, 6]).Single()).Distinct().Order().SequenceEqual([1, 3]), "croquis : vues le même jour, le hasard choisit");
    Check(seeds.Select(s => string.Join(",", Pick(2, s))).Distinct().Count() == 2, "croquis : l'ordre est au hasard");
    Check(Pick(50, 1).Order().SequenceEqual([1, 2, 3, 4, 5, 6]) && Pick(0, 1).Count == 0 && Pick(10, 1, 0).Count == 0, "croquis : jamais deux fois la même, pas plus qu'il n'y en a");
    Check(SketchDraw.PlanText(10, 120) == "10 images de 2 min : 20 minutes" && SketchDraw.PlanText(1, 30) == "1 image de 30 s : 30 secondes"
          && SketchDraw.PlanText(2, 30) == "2 images de 30 s : 1 minute" && SketchDraw.PlanText(5, 30) == "5 images de 30 s : 2 min 30 s"
          && SketchDraw.PoolText(4, 10) == "4 images dans ces tableaux : la séance en montrera 4, sans répétition.", "croquis : les phrases de l'écran de départ");

    var now = 5.0;
    var t = new SketchTimer(120, () => now);
    now += 48;
    Check(t.Text == "1:12" && Math.Abs(t.Fraction - 0.4) < 1e-9, "minuteur : 48 s passées sur 2 min, il reste 1:12");
    t.Pause();
    now += 600;
    t.Pause();
    Check(t.Paused && t.Text == "1:12", "minuteur : la pause ne prend pas de temps");
    t.Resume(); t.Resume();
    now += 71.5;
    Check(t.Text == "0:01" && !t.Done, "minuteur : 0:00 seulement quand c'est fini");
    now += 10;
    Check(t.Done && t.Text == "0:00" && t.Fraction == 1, "minuteur : fini, il ne dépasse pas");
    t.Restart();
    now += 1;
    Check(t.Text == "1:59", "minuteur : l'image suivante a tout son temps");
    t.Pause(); t.Restart();
    now += 5;
    Check(t.Paused && t.Text == "2:00", "minuteur : en pause, l'image suivante attend");
}

// ---- Organisation: a project's stages (ProjectStages), a transition's levels and their question (Paliers) ----
{
    ProjectTask T(int id, bool stage = false, int? of = null, bool done = false) => new() { Id = id, Text = "t" + id, SortOrder = id, IsStage = stage, StageId = of, IsDone = done };
    Check(ProjectStages.Of([T(1), T(2)]).Count == 0 && ProjectStages.Next([T(1, done: true), T(2)])?.Id == 2 && ProjectStages.Where([]) == "", "étapes de projet : sans étape, une simple liste");
    List<ProjectTask> lines = [T(1, done: true), T(2, stage: true), T(3, stage: true), T(4, of: 3), T(5, of: 99, done: true), T(6, stage: true)];
    var stages = ProjectStages.Of(lines);
    Check(stages.Count == 3 && stages[0].Tasks.Select(t => t.Id).SequenceEqual([1, 5]) && stages[0].Progress == "fini" && stages[2].Progress == "pas découpé",
        "étapes de projet : les tâches sans étape (ou d'une étape inconnue) vont dans la première");
    Check(ProjectStages.Current(stages) == 1 && ProjectStages.Where(stages) == "étape 2 sur 3" && ProjectStages.Next(lines)?.Id == 4, "étapes de projet : on en est à la première pas finie");
    lines[3].IsDone = true;
    Check(ProjectStages.Current(ProjectStages.Of(lines)) == 2 && ProjectStages.Next(lines) is null, "étapes de projet : une étape pas découpée n'a pas de prochaine tâche");

    var now = new DateTime(2026, 12, 26, 10, 0, 0);
    TransitionStep S(int id, int addedDaysAgo = 30, bool done = false, bool fact = false) => new() { Id = id, TransitionId = 1, Text = "p" + id, SortOrder = id, IsDone = done, IsFact = fact, CreatedAt = now.AddDays(-addedDaysAgo), DoneAt = done ? now.AddDays(-21) : null };
    TransitionStep? Ask(DateTime at, params TransitionStep[][] all) => Paliers.ToAsk(all, at, out _);
    var home = S(1, 90, done: true);
    var work = S(2, 90);
    Check(Paliers.ForHowLong(Paliers.StartedAt([home, work], work), now) == "depuis 3 semaines" && Paliers.HeldSince(new DateTime(2026, 9, 3), now) == "depuis septembre"
          && Paliers.HeldSince(new DateTime(2025, 9, 3), now) == "depuis septembre 2025" && Paliers.HeldSince(new DateTime(2026, 12, 1), now) == "depuis le 1er décembre", "paliers : depuis quand");
    Check(Ask(now, [home, work])?.Id == 2 && Ask(now, [S(3, 3)]) is null && Ask(now, [S(4, fact: true)]) is null && Ask(now, [home]) is null,
        "carte : le palier en cours, vieux d'une semaine au moins, jamais un fait");
    // Shown and ignored: that day only, then two weeks for this level, then nothing more.
    Paliers.MarkAsked(work, now);
    Check(Paliers.ToAsk([[home, work]], now.AddHours(5), out var again) == work && again, "carte : la même le même jour, sans la compter deux fois");
    var theatre = S(5);
    Check(Ask(now.AddDays(1), [home, work], [theatre]) is null && Ask(now.AddDays(6), [home, work], [theatre]) is null && Ask(now.AddDays(7), [home, work], [theatre]) == theatre,
        "carte : pas de relance le lendemain, une par semaine en tout");
    Check(Ask(now.AddDays(7), [home, work]) is null && Ask(now.AddDays(14), [home, work]) == work, "carte : le même palier, pas avant deux semaines");
    Paliers.MarkAsked(theatre, now.AddDays(7));
    Check(Ask(now.AddDays(60), [home, work], [theatre]) is null, "carte : ignorée deux fois de suite, elle se tait");
    Paliers.Answer(work, Paliers.NoLonger, now.AddDays(60));
    work.AskMisses = theatre.AskMisses = 0; // what ClearMisses writes
    Check(Ask(now.AddDays(60), [home, work], [theatre]) == theatre && !work.AskOpen, "carte : une réponse la réveille");
    Paliers.Answer(work, Paliers.NoLonger, now.AddDays(61));
    Check(Paliers.Offer(work, now.AddDays(61)) == PalierOffer.None, "réponses : deux fois la même semaine ne comptent qu'une");
    Paliers.Answer(work, Paliers.NoLonger, now.AddDays(74));
    Check(Paliers.Offer(work, now.AddDays(74)) == PalierOffer.Next, "réponses : « plus vraiment » deux fois de suite propose le suivant");
    Paliers.Decline(work, now.AddDays(74));
    Check(Paliers.Offer(work, now.AddDays(74)) == PalierOffer.None, "réponses : « pas encore » repart de zéro");
    Paliers.Answer(work, Paliers.Often, now.AddDays(80));
    Check(Paliers.Offer(work, now.AddDays(139)) == PalierOffer.None && Paliers.Offer(work, now.AddDays(140)) == PalierOffer.Split, "réponses : « souvent » depuis deux mois propose de couper");
}
{
    var factory = new SqliteConnectionFactory();
    new SchemaInitializer(factory).EnsureCreated();
    using (var c = factory.CreateOpenConnection())
        Check(Scalar(c, "SELECT COUNT(*) FROM pragma_table_info('ProjectTask') WHERE name IN ('IsStage', 'StageId', 'DoneAt')") is 3L
              && Scalar(c, "SELECT COUNT(*) FROM pragma_table_info('TransitionStep') WHERE name IN ('IsFact', 'Effort', 'EffortAt', 'EffortSince', 'EffortCount', 'AskedAt', 'AskOpen', 'AskMisses')") is 8L,
            "organisation : une ancienne base reçoit les nouvelles colonnes");
    var repo = new TransitionStepRepository(factory);
    var a = repo.Add(new TransitionStep { TransitionId = 434343, Text = "un", SortOrder = 0 });
    var b = repo.Add(new TransitionStep { TransitionId = 434343, Text = "deux", SortOrder = 1 });
    var row = repo.GetByTransition(434343)[0];
    Paliers.MarkAsked(row, new DateTime(2026, 12, 26, 9, 30, 0));
    Paliers.Answer(row, Paliers.Sometimes, new DateTime(2026, 12, 26, 9, 31, 0));
    repo.SaveAsk(row);
    repo.SetFact(b, true);
    var read = repo.GetByTransition(434343);
    Check(read[0] is { Effort: Paliers.Sometimes, EffortCount: 1, AskOpen: false, AskMisses: 1, IsFact: false } && read[0].AskedAt == new DateTime(2026, 12, 26, 9, 30, 0)
          && read[0].EffortSince == new DateTime(2026, 12, 26, 9, 31, 0) && read[1].IsFact, "paliers : la réponse et la carte relues telles quelles");
    repo.ClearMisses();
    Check(repo.GetByTransition(434343).All(s => s.AskMisses == 0), "paliers : une réponse efface les cartes ignorées");
    using (var c = factory.CreateOpenConnection()) Exec(c, "DELETE FROM TransitionStep WHERE TransitionId = 434343 OR Text = $v;", "-");
}

// ---- « Corbeille Akashic » (AkashicBin) in default mode: to the bin, restore, remove for good ----
{
    var factory = new SqliteConnectionFactory();
    new SchemaInitializer(factory).EnsureCreated();
    var bin = new AkashicBin(factory);
    void Put(string relativePath)
    {
        var full = MediaStorage.ResolveFullPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [1, 2, 3]);
    }
    long Count(string sql) { using var c = factory.CreateOpenConnection(); return (long)Scalar(c, sql)!; }
    using (var c = factory.CreateOpenConnection())
        Run(c, """
            INSERT INTO JournalEntry (Title, Text, EntryDate, Tags) VALUES ('', 'Marche au bord de l''Erdre.', '2026-12-01T00:00:00', '');
            INSERT INTO JournalPhoto (EntryId, ImagePath) VALUES (1, 'media\journal\bin-a.jpg'), (1, 'media\journal\bin-b.jpg');
            INSERT INTO Observation (ArtworkId, Subject, Content, CreatedAt, OwnerKind, OwnerId) VALUES (0, 'Lumiere', 'douce', '2026-12-01T10:00:00', 'JournalEntry', 1);
            INSERT INTO Recipe (Title, Category, Ingredients, Instructions, Notes, Tags, CoverImagePath, CreatedAt, Servings) VALUES ('Taboule', 'Salade', '', '', '', '', 'media\covers\bin-taboule.jpg', '2026-12-01T12:00:00', 4);
            INSERT INTO Observation (ArtworkId, Subject, Content, CreatedAt, OwnerKind, OwnerId) VALUES (0, 'Persil', 'plat', '2026-12-01T12:30:00', 'Recipe', 1);
            INSERT INTO PersonalProject (Title, Description, Status, CreatedAt) VALUES ('Demenagement', '', 0, '2026-12-01T09:00:00');
            INSERT INTO ProjectTask (ProjectId, Text, IsDone, SortOrder) VALUES (1, 'cartons', 0, 0), (1, 'adresse', 0, 1);
            INSERT INTO Recueil (Title, CreatedAt) VALUES ('Sans classement', '2026-01-01T00:00:00'), ('Hiver', '2026-12-01T00:00:00');
            INSERT INTO Poem (RecueilId, Title, Text, Tags, CreatedAt) VALUES (2, 'Neige', 'blanc', '', '2026-12-01T00:00:00');
            """);
    foreach (var f in new[] { @"media\journal\bin-a.jpg", @"media\journal\bin-b.jpg", @"media\covers\bin-taboule.jpg" }) Put(f);
    var entries = new JournalEntryRepository(factory);
    var recipes = new RecipeRepository(factory);

    bin.Put("JournalEntry", 1);
    Check(entries.GetAll().Count == 0 && entries.GetById(1) is null, "bin: an entry in the bin is out of the journal");
    Check(Count("SELECT COUNT(*) FROM JournalPhoto WHERE EntryId = 1") == 2 && File.Exists(MediaStorage.ResolveFullPath(@"media\journal\bin-a.jpg"))
          && Count("SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'JournalEntry'") == 1, "bin: its photos, files and observations stay as they are");
    Check(new ObservationRepository(factory).GetAllWithOwner().All(o => o.OwnerKind != "JournalEntry"), "bin: its observations are out of the observation lists");
    Check(bin.List() is [{ Table: "JournalEntry", Kind: "Entrée de journal", Title: "Journal du 1 décembre 2026" } e] && e.GoesAt.Date == e.DeletedAt.Date.AddDays(30) && bin.Count() == 1,
        "bin: listed with its kind, title and the day it goes");
    using (var c = factory.CreateOpenConnection()) Run(c, "INSERT INTO JournalEntry (Title, Text, EntryDate, Tags) VALUES ('', 'Autre texte.', '2026-12-01T08:00:00', '')");
    Check(bin.Restore("JournalEntry", 1) is { Length: > 0 } && entries.GetAll().Count == 1, "bin: not restored over another entry of the same day (said why)");
    using (var c = factory.CreateOpenConnection()) Run(c, "DELETE FROM JournalEntry WHERE Id = 2");
    Check(bin.Restore("JournalEntry", 1) is null && entries.GetById(1)?.Text == "Marche au bord de l'Erdre." && Count("SELECT COUNT(*) FROM JournalPhoto WHERE EntryId = 1") == 2 && bin.Count() == 0,
        "bin: restored with its photos");

    var poems = new PoemRepository(factory);
    bin.Put("Recueil", 2);
    Check(new RecueilRepository(factory).GetAll().All(r => r.Id != 2) && poems.GetAll().Single().RecueilId == 1 && Count("SELECT RecueilId FROM Poem") == 2,
        "bin: a recueil's poems show in « Sans classement » meanwhile, still in it underneath");
    bin.Restore("Recueil", 2);
    Check(poems.GetAll().Single().RecueilId == 2, "bin: the restored recueil has its poems back");

    bin.Put("PersonalProject", 1);
    bin.Put("ProjectTask", 1);
    Check(new PersonalProjectRepository(factory).GetAll().Count == 0 && new ProjectTaskRepository(factory).GetByProject(1).Count == 1, "bin: a project in the bin; a task in the bin is out of its list");
    bin.Restore("ProjectTask", 1);
    Check(new PersonalProjectRepository(factory).GetAll().Count == 1 && new ProjectTaskRepository(factory).GetByProject(1).Count == 2, "bin: restoring a task brings its project back too");
    // Alt+↑/↓ on a task: the order written back, one SortOrder per line.
    var taskRepo = new ProjectTaskRepository(factory);
    var taskIds = taskRepo.GetByProject(1).Select(t => t.Id).ToList();
    taskRepo.SetOrder(LineOrder.Move(taskIds, taskIds[1], -1)!);
    Check(taskRepo.GetByProject(1).Select(t => t.Id).SequenceEqual(new[] { taskIds[1], taskIds[0] }), "organisation: a task moved up takes the place above");
    // A stage goes to the bin, comes back and is removed with its tasks.
    var stage = taskRepo.Add(new ProjectTask { ProjectId = 1, Text = "étape", IsStage = true, SortOrder = 5 });
    var inStage = taskRepo.Add(new ProjectTask { ProjectId = 1, Text = "dedans", StageId = stage, SortOrder = 6 });
    taskRepo.SetDone(inStage, true);
    Check(taskRepo.GetByProject(1).Single(t => t.Id == inStage) is { StageId: not null, DoneAt: not null }, "organisation: a task keeps its stage and the day it was done");
    var before = bin.Count();
    bin.Put("ProjectTask", stage);
    Check(taskRepo.GetByProject(1).Count == 2 && bin.Count() == before + 1, "bin: a stage takes its tasks along, one line in the bin");
    bin.Restore("ProjectTask", inStage);
    Check(taskRepo.GetByProject(1).Count == 4, "bin: a restored task brings its stage back");
    bin.Put("ProjectTask", stage);
    bin.Restore("ProjectTask", stage);
    Check(taskRepo.GetByProject(1).Count == 4, "bin: a restored stage brings its tasks back");
    bin.Put("ProjectTask", stage);
    bin.Purge("ProjectTask", stage);
    Check(Count("SELECT COUNT(*) FROM ProjectTask") == 2, "bin: a stage removed for good goes with its tasks");

    bin.Purge("Recipe", 1);
    Check(recipes.GetAll().Count == 1, "bin: « Supprimer définitivement » leaves an item in use alone");
    bin.Put("Recipe", 1);
    Check(recipes.GetAll().Count == 0 && File.Exists(MediaStorage.ResolveFullPath(@"media\covers\bin-taboule.jpg")), "bin: a recipe in the bin keeps its cover file");
    bin.Purge("Recipe", 1);
    Check(Count("SELECT COUNT(*) FROM Recipe") == 0 && Count("SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'Recipe'") == 0
          && !File.Exists(MediaStorage.ResolveFullPath(@"media\covers\bin-taboule.jpg")), "bin: removed for good with its observations and its cover file");

    bin.Put("JournalEntry", 1, DateTime.Now.AddDays(-31));
    bin.Put("PersonalProject", 1, DateTime.Now.AddDays(-29));
    Check(bin.PurgeExpired() == 1 && Count("SELECT COUNT(*) FROM JournalEntry") == 0 && Count("SELECT COUNT(*) FROM JournalPhoto") == 0
          && Count("SELECT COUNT(*) FROM Observation") == 0 && !File.Exists(MediaStorage.ResolveFullPath(@"media\journal\bin-a.jpg")),
        "bin: after 30 days the entry goes for good, with its photos, observations and files");
    Check(Count("SELECT COUNT(*) FROM PersonalProject") == 1 && bin.Count() == 1, "bin: what has waited 29 days stays");
    Check(bin.Empty() == 1 && Count("SELECT COUNT(*) FROM PersonalProject") == 0 && Count("SELECT COUNT(*) FROM ProjectTask") == 0 && bin.Count() == 0,
        "bin: « Vider la corbeille » removes the project and its tasks");

    // An album: « Ranger » keeps it out of view; « Supprimer » takes its photos along, restore brings them back.
    var albums = new PhotoAlbumRepository(factory);
    var photos = new PhotoRepository(factory);
    var albumId = albums.Add(new AkashicRecords.Domain.PhotoAlbum { Name = "Atelier", CreatedAt = new DateTime(2026, 12, 3, 9, 0, 0) });
    foreach (var f in new[] { @"media\archive\bin-p1.jpg", @"media\archive\bin-p2.jpg", @"media\archive\bin-p3.jpg" }) Put(f);
    using (var c = factory.CreateOpenConnection())
        Run(c, $"""
            INSERT INTO Photo (ImagePath, Title, Description, Tags, IsFavorite, AlbumId, ImportedAt) VALUES
              ('media\archive\bin-p1.jpg', 'un', '', '', 0, {albumId}, '2026-12-03T09:00:00'),
              ('media\archive\bin-p2.jpg', 'deux', '', '', 0, {albumId}, '2026-12-03T09:00:01'),
              ('media\archive\bin-p3.jpg', 'trois', '', '', 0, {albumId}, '2026-12-03T09:00:02');
            """);
    albums.SetHidden(albumId, true);
    Check(albums.GetAll().Single(a => a.Id == albumId).IsHidden && photos.GetAll().Count(p => p.AlbumId == albumId) == 3, "album: put away, still listed (IsHidden) with its photos");
    albums.SetHidden(albumId, false);
    Check(!albums.GetAll().Single(a => a.Id == albumId).IsHidden, "album: « Ressortir » brings it back in view");
    bin.Put("Photo", photos.GetAll().Single(p => p.Title == "trois").Id, DateTime.Now.AddMinutes(-5)); // deleted before, on its own
    bin.Put("PhotoAlbum", albumId);
    Check(albums.GetAll().All(a => a.Id != albumId) && photos.GetAll().All(p => p.AlbumId != albumId), "album: in the bin, with its photos");
    Check(bin.List() is var listed && listed.Count(e => e.Table == "PhotoAlbum" && e.Title == "Atelier" && e.Detail == "2 photo(s)") == 1
          && listed.Count(e => e.Table == "Photo") == 1 && bin.Count() == 2, "album: one item in the bin (2 photos with it), the photo deleted before on its own");
    bin.Restore("PhotoAlbum", albumId);
    Check(albums.GetAll().Any(a => a.Id == albumId) && photos.GetAll().Count(p => p.AlbumId == albumId) == 2 && bin.Count() == 1,
        "album: restored with the photos that went with it (not the one deleted before)");
    bin.Put("PhotoAlbum", albumId);
    bin.Purge("PhotoAlbum", albumId);
    Check(Count($"SELECT COUNT(*) FROM PhotoAlbum WHERE Id = {albumId}") == 0 && Count("SELECT COUNT(*) FROM Photo WHERE Title IN ('un', 'deux')") == 0
          && !File.Exists(MediaStorage.ResolveFullPath(@"media\archive\bin-p1.jpg")) && Count("SELECT COUNT(*) FROM Photo WHERE Title = 'trois' AND AlbumId IS NULL") == 1,
        "album: removed for good with its photos and files; the photo deleted before stays in the bin, without an album");
    bin.Empty();

    // Removed for good: a photo's earlier versions (<root>.edit-*) go with it; a picture another row still uses stays.
    // Same rules as the phone's UnusedMediaTest.
    bool Here(string relativePath) => File.Exists(MediaStorage.ResolveFullPath(relativePath));
    var versions = new[] { @"media\archive\ver.jpg", @"media\archive\ver.jpg.edit-1a2b3c4d.jpg", @"media\archive\ver.jpg.edit-9f8e7d6c.from-1a2b3c4d.jpg" };
    foreach (var f in versions.Concat([@"media\archive\shared.jpg", @"media\archive\shared.jpg.edit-00000001.jpg"])) Put(f);
    var verId = photos.Add(new AkashicRecords.Domain.Photo { ImagePath = versions[2], ImportedAt = DateTime.Now });
    var sharedEdit = photos.Add(new AkashicRecords.Domain.Photo { ImagePath = @"media\archive\shared.jpg.edit-00000001.jpg", ImportedAt = DateTime.Now });
    var sharedId = photos.Add(new AkashicRecords.Domain.Photo { ImagePath = @"media\archive\shared.jpg", ImportedAt = DateTime.Now });
    bin.Put("Photo", verId);
    bin.Purge("Photo", verId);
    Check(versions.All(v => !Here(v)), "bin: a photo removed for good takes its original and every earlier version");
    bin.Put("Photo", sharedId);
    bin.Purge("Photo", sharedId);
    Check(Here(@"media\archive\shared.jpg") && Here(@"media\archive\shared.jpg.edit-00000001.jpg"),
        "bin: the versions of a picture another photo still uses stay");

    // Recipe versions: one line per dish, and the others stay together when the first one goes for good.
    {
        var repo = new RecipeRepository(factory);
        int Version(string name, int? of, int day) => repo.Add(new Recipe { Title = "Versions", VersionName = name, VersionOfId = of, CreatedAt = new DateTime(2026, 12, day) });
        var vegan = Version("Vegan", null, 1);
        var classic = Version("", vegan, 2);
        var light = Version("Légère", vegan, 3);
        List<Recipe> Dish() => repo.GetAll().Where(r => r.Title == "Versions").ToList();
        Check(RecipeVersions.OnePerDish(Dish()).Single().Id == vegan && RecipeVersions.OnePerDish(Dish(), classic).Single().Id == classic,
            "versions: one line per dish, the open version standing for it");
        Check(string.Join("|", RecipeVersions.Of(Dish(), repo.GetById(light)!).Select((r, i) => RecipeVersions.Label(r.VersionName, i))) == "Vegan|Version 2|Légère",
            "versions: in order, with their names");
        bin.Put("Recipe", vegan);
        Check(RecipeVersions.OnePerDish(Dish()).Single().Id == classic, "versions: the first one in the bin, the next stands for the dish");
        bin.Purge("Recipe", vegan);
        Check(RecipeVersions.OnePerDish(Dish()).Single().Id == classic && repo.GetById(classic)!.VersionOfId is null && repo.GetById(light)!.VersionOfId == classic,
            "versions: the first one gone for good, the others are still one dish");
        repo.Delete(light);
        repo.Delete(classic);
    }

    // Removed for good on another device (a pulled delete): this computer's file goes too, only when the sync listed
    // it, no row names it nor a version of it, and it is over an hour old.
    using (var c = factory.CreateOpenConnection())
        Run(c, """
            CREATE TABLE IF NOT EXISTS sync_file(Id INTEGER PRIMARY KEY AUTOINCREMENT, Path TEXT NOT NULL UNIQUE, Hash TEXT NOT NULL, Size INTEGER NOT NULL);
            INSERT OR IGNORE INTO sync_file (Path, Hash, Size) VALUES ('media/archive/sweep-gone.jpg', 'h', 3), ('media/archive/sweep-kept.jpg', 'h', 3),
              ('media/archive/sweep-fresh.jpg', 'h', 3), ('media/archive/shared.jpg', 'h', 3);
            """);
    var sweepKept = photos.Add(new AkashicRecords.Domain.Photo { ImagePath = @"media\archive\sweep-kept.jpg", ImportedAt = DateTime.Now });
    foreach (var f in new[] { "sweep-gone.jpg", "sweep-kept.jpg", "sweep-local.jpg", "sweep-fresh.jpg" })
    {
        Put(@"media\archive\" + f);
        if (f != "sweep-fresh.jpg") File.SetLastWriteTime(MediaStorage.ResolveFullPath(@"media\archive\" + f), DateTime.Now.AddHours(-2));
    }
    var swept = UnusedMediaFiles.SweepArchive(factory);
    Check(swept == 1 && !Here(@"media\archive\sweep-gone.jpg") && Here(@"media\archive\sweep-kept.jpg") && Here(@"media\archive\sweep-local.jpg")
          && Here(@"media\archive\sweep-fresh.jpg") && Here(@"media\archive\shared.jpg"),
        "sweep: only the listed, old file no row names goes (not one in use, nor one never sent, nor one just written)");
    var many = Enumerable.Range(1, 30).Select(i => ($"p{i}.jpg", DateTime.Now.AddHours(-2))).ToList();
    using (var c = factory.CreateOpenConnection())
    {
        Run(c, string.Join(";", many.Select(m => $"INSERT OR IGNORE INTO sync_file (Path, Hash, Size) VALUES ('media/archive/mass/{m.Item1}', 'h', 1)")));
        Check(UnusedMediaFiles.SweepTargets(c, "media/archive/mass/", many, DateTime.Now).Count == 0, "sweep: never most of a folder at once");
        Run(c, $"DELETE FROM sync_file WHERE Path LIKE 'media/archive/%'; DELETE FROM Photo WHERE Id IN ({sharedEdit}, {sweepKept});");
    }
    foreach (var f in new[] { "shared.jpg", "shared.jpg.edit-00000001.jpg", "sweep-kept.jpg", "sweep-local.jpg", "sweep-fresh.jpg" })
        File.Delete(MediaStorage.ResolveFullPath(@"media\archive\" + f));

    // « Déjà dans les Archives ? » (ArchiveDuplicates): the same content under any name is found; a photo in the
    // Corbeille no longer counts; another picture is not taken for it.
    var dupDir = Path.Combine(baseDir, "dup-sources");
    Directory.CreateDirectory(dupDir);
    var dupA = Path.Combine(dupDir, "IMG_20240512_143322.jpg");
    var dupACopy = Path.Combine(dupDir, "copie de la photo.jpg");
    var dupB = Path.Combine(dupDir, "autre.jpg");
    File.WriteAllBytes(dupA, Encoding.UTF8.GetBytes("photo A " + Guid.NewGuid()));
    File.Copy(dupA, dupACopy, true);
    File.WriteAllBytes(dupB, Encoding.UTF8.GetBytes("photo B " + Guid.NewGuid()));
    var dupId = photos.Add(new AkashicRecords.Domain.Photo { ImagePath = new MediaStorage().ImportArchivePhoto(dupA), ImportedAt = DateTime.Now });
    var dups = new ArchiveDuplicates(factory);
    Check(dups.Contains(ArchiveDuplicates.HashOf(dupACopy)) && !dups.Contains(ArchiveDuplicates.HashOf(dupB)),
        "doublons : la même photo sous un autre nom est reconnue, une autre non");
    dups.Add(ArchiveDuplicates.HashOf(dupB));
    Check(dups.Contains(ArchiveDuplicates.HashOf(dupB)), "doublons : la même photo deux fois dans un import n'est gardée qu'une fois");
    bin.Put("Photo", dupId);
    Check(!new ArchiveDuplicates(factory).Contains(ArchiveDuplicates.HashOf(dupA)), "doublons : une photo mise à la corbeille peut être réimportée");
    bin.Empty();
    Directory.Delete(dupDir, true);

    // The bin's cascades, the SAME cases as the phone's AkashicBinTest (tests/bin-purge.tsv).
    {
        var fixtureDir = new DirectoryInfo(AppContext.BaseDirectory);
        while (fixtureDir is not null && !File.Exists(Path.Combine(fixtureDir.FullName, "tests", "bin-purge.tsv"))) fixtureDir = fixtureDir.Parent;
        Check(fixtureDir is not null, "corbeille : tests/bin-purge.tsv trouvé");
        if (fixtureDir is not null)
        {
            var lines = File.ReadAllLines(Path.Combine(fixtureDir.FullName, "tests", "bin-purge.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
            var baseSql = lines.First(p => p[0] == "SETUP_BASE")[1];
            string[] wipe = ["CanvasConnector", "CanvasElement", "Reference", "Observation", "ArtisticProject", "JournalPhoto", "JournalEntry", "BookHighlight", "Book", "Ticket", "LearnCard", "LearnWord", "CalendarEventLink", "CalendarEvent", "Artwork", "WishItem", "Inspiration"];
            foreach (var p in lines.Where(p => p[0] != "SETUP_BASE"))
            {
                using (var c = factory.CreateOpenConnection())
                {
                    foreach (var t in wipe) Run(c, $"DELETE FROM \"{t}\"");
                    Run(c, p[1] == "BASE" ? baseSql : p[1]);
                }
                foreach (var step in p[2].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var w = step.Split(' ');
                    switch (w[0])
                    {
                        case "put": bin.Put(w[1], int.Parse(w[2]), DateTime.Now.AddDays(-int.Parse(w[3]))); break;
                        case "restore": bin.Restore(w[1], int.Parse(w[2])); break;
                        case "purge": bin.Purge(w[1], int.Parse(w[2])); break;
                        case "expire": bin.PurgeExpired(); break;
                        default: Check(false, $"corbeille [{p[0]}] : étape inconnue « {step} »"); break;
                    }
                }
                foreach (var check in p[3].Split(" | "))
                {
                    var (sql, expected) = (check.Split(" => ")[0], long.Parse(check.Split(" => ")[1]));
                    var got = sql == "LIST" ? bin.List().Count : Count(sql);
                    Check(got == expected, $"corbeille [{p[0]}] : {sql} = {got}, attendu {expected}");
                }
            }
            using (var c = factory.CreateOpenConnection()) foreach (var t in wipe) Run(c, $"DELETE FROM \"{t}\"");
        }
    }

    // The learning games' tables (LearnRepository): words in the bin as « Mot », one card per game + item.
    {
        var learn = new LearnRepository(factory);
        var wordId = learn.AddWord("sérendipité", "Trouver ce qu'on ne cherchait pas", source: "Dictionnaire");
        Check(learn.GetWords().Single(w => w.Id == wordId).Source == "Dictionnaire", "apprendre : un mot ajouté se relit");
        var wordKey = learn.GetWords().Single(w => w.Id == wordId).CreatedAt;
        learn.UpsertCard(new LearnCard(0, "mots", wordKey, null, 0, 2.5, 0, 0, null, ""));
        learn.UpsertCard(new LearnCard(0, "mots", wordKey, "2026-01-01", 3, 2.6, 1, 0, "2025-12-29", ""));
        Check(learn.GetCard("mots", wordKey) is { Reps: 1, Due: "2026-01-01" } && learn.DueCards("mots", new DateTime(2026, 1, 1)).Count == 1
              && learn.DueCards("mots", new DateTime(2025, 12, 31)).Count == 0, "apprendre : une carte par jeu et élément, due au bon jour");
        learn.DeleteWord(wordId);
        Check(learn.GetWords().All(w => w.Id != wordId) && bin.List().Any(e => e.Table == "LearnWord" && e.Kind == "Mot" && e.Title == "sérendipité"),
            "apprendre : un mot supprimé va dans la corbeille (« Mot »)");
        bin.Purge("LearnWord", wordId);
        Check(learn.GetCard("mots", wordKey) is null, "apprendre : purgé, sa carte part avec lui");

        // « écrit le » changed: the poem's « Vers manquant » card (keyed on its CreatedAt) follows, the same row.
        var verse = new PoemRepository(factory);
        var poemId = verse.Add(new Poem { Title = "Vers de test", Text = "un\ndeux\ntrois\nquatre", CreatedAt = new DateTime(2026, 3, 1, 9, 30, 0) });
        string PoemKey() { using var c = factory.CreateOpenConnection(); return (string)Scalar(c, $"SELECT CreatedAt FROM Poem WHERE Id = {poemId}")!; }
        var oldKey = PoemKey();
        learn.UpsertCard(new LearnCard(0, "vers", oldKey, "2026-12-20", 3, 2.7, 2, 1, "2026-12-17", ""));
        var cardId = learn.GetCard("vers", oldKey)!.Id;
        verse.UpdateCreatedAt(poemId, new DateTime(2026, 2, 14, 9, 30, 0));
        var newKey = PoemKey();
        Check(newKey != oldKey && learn.GetCard("vers", oldKey) is null && learn.GetCard("vers", newKey) is { Reps: 2, Lapses: 1, Due: "2026-12-20" } c2 && c2.Id == cardId,
            "apprendre : changer « écrit le » d'un poème garde sa carte « Vers manquant » (même ligne, nouvelle clé)");
        // Another card already on the new key (two poems written at the same instant): nothing moves, nothing breaks.
        learn.UpsertCard(new LearnCard(0, "vers", new DateTime(2026, 1, 5, 9, 30, 0).ToString("O"), null, 0, 2.5, 0, 0, null, ""));
        verse.UpdateCreatedAt(poemId, new DateTime(2026, 1, 5, 9, 30, 0));
        Check(PoemKey() == new DateTime(2026, 1, 5, 9, 30, 0).ToString("O") && learn.GetCard("vers", newKey)?.Id == cardId,
            "apprendre : la clé déjà prise, la date change quand même et aucune carte n'est écrasée");
    }

    // The calendar's ticket chips (TicketRepository): a ticket in the bin no longer shows on its event.
    {
        using (var c = factory.CreateOpenConnection())
        {
            Run(c, "DELETE FROM Ticket");
            Run(c, "INSERT INTO Ticket (Id, Title, FilePath, MimeType, Date, EventId, EventTitle, CreatedAt) VALUES " +
                   "(901, 'Train', 'tickets/a.pdf', 'application/pdf', '2026-12-10', 77, 'Festival', '2026-12-01T10:00:00'), " +
                   "(902, 'Entrée', 'tickets/b.pdf', 'application/pdf', '2026-12-11', 77, 'Festival', '2026-12-01T10:00:00')");
        }
        var tickets = new TicketRepository(factory);
        Check(tickets.ByEvent()[77].Count == 2, "billets : les deux billets d'un événement s'affichent");
        bin.Put("Ticket", 902);
        Check(tickets.ByEvent()[77].Select(t => t.Id).SequenceEqual([901]), "billets : un billet mis à la corbeille ne s'affiche plus sur l'agenda");

        // An event moved on the PC: its tickets follow (days, name, a ticket at the old departure time takes the new one).
        using (var c = factory.CreateOpenConnection())
        {
            Run(c, "DELETE FROM Ticket");
            Run(c, "INSERT INTO Ticket (Id, Title, FilePath, MimeType, Date, EventId, EventTitle, CreatedAt, Hour, Minute) VALUES " +
                   "(911, 'Aller', 'tickets/a.pdf', 'application/pdf', '2026-12-10', 78, 'Festival', '2026-12-01T10:00:00', 7, 15), " +
                   "(912, 'Retour', 'tickets/b.pdf', 'application/pdf', '2026-12-12', 78, 'Festival', '2026-12-01T10:00:00', 18, 0), " +
                   "(913, 'Veille', 'tickets/c.pdf', 'application/pdf', '2026-12-09', 78, 'Festival', '2026-12-01T10:00:00', NULL, NULL)");
        }
        var followed = tickets.FollowEvent(78, new DateTime(2026, 12, 10), new DateTime(2026, 12, 12), 7, 15, "Festival d'hiver",
            new DateTime(2026, 12, 17), new DateTime(2026, 12, 19), 9, 30);
        string Row(int id) { using var c = factory.CreateOpenConnection(); return (string)Scalar(c, $"SELECT Date || ' ' || COALESCE(Hour, '-') || ':' || COALESCE(Minute, '-') || ' ' || EventTitle FROM Ticket WHERE Id = {id}")!; }
        Check(followed == 3 && Row(911) == "2026-12-17 9:30 Festival d'hiver" && Row(912) == "2026-12-19 18:0 Festival d'hiver" && Row(913) == "2026-12-16 -:- Festival d'hiver",
            "billets : l'événement déplacé sur le PC, ses billets suivent (jours, nom, heure de départ)");
        Check(TicketRepository.FollowedDate(new DateTime(2026, 12, 12), new DateTime(2026, 12, 10), new DateTime(2026, 12, 12), new DateTime(2026, 12, 17), new DateTime(2026, 12, 18))
              == new DateTime(2026, 12, 17), "billets : voyage raccourci, un billet hors des nouveaux jours va au premier");
        using (var c = factory.CreateOpenConnection()) Run(c, "DELETE FROM Ticket");
    }

    // Calendrier › « Carnet » (Contact): add, change, search (same cases as the phone, ContactTest), bin.
    {
        var contacts = new ContactRepository(factory);
        var zoe = new Contact { Name = "Zoé Martin", Address = "3 rue des Écoles\n69007 Lyon", Phone = "06 12 34 56 78", Email = "zoe@exemple.fr", Notes = "Code B12" };
        contacts.Add(zoe);
        contacts.Add(new Contact { Name = "Éric" });
        contacts.Add(new Contact { Name = "Zoé Martin" });
        Check(contacts.GetAll() is { Count: 3 } all && all[0].Name == "Éric" && contacts.GetById(zoe.Id) is { CreatedAt.Length: > 0 } read && read.Address == zoe.Address,
            "carnet : classé à la française, deux personnes du même nom restent deux, l'adresse garde ses lignes");
        string[] yes = ["", "zoe", "LYON", "ecoles zoé", "0612", "3456", "06 12", "b12", "exemple"], no = ["paris", "zoe paris", "0799"];
        Check(yes.All(zoe.Matches) && !no.Any(zoe.Matches), "carnet : la recherche trouve un nom, une ville, un numéro, sans accents ni ordre");
        Check(Contact.KeepEdit("a", "a", "b") == "b" && Contact.KeepEdit("a", "c", "b") == "c", "carnet : une fiche changée ailleurs pendant qu'elle est ouverte garde les deux modifications");
        zoe.Address = "8 quai Claude Bernard\n69007 Lyon";
        contacts.Update(zoe);
        Check(new GlobalSearchService(factory).Search("claude bernard", 10).Any(r => r is { Kind: SearchResultKind.Contact, Section: "Calendrier" } && r.PrimaryId == zoe.Id),
            "carnet : une adresse se trouve par la recherche générale");
        bin.Put("Contact", zoe.Id);
        Check(contacts.GetById(zoe.Id) is null && bin.List().Any(e => e is { Table: "Contact", Kind: "Adresse", Detail: "8 quai Claude Bernard, 69007 Lyon" }), "carnet : supprimée, la fiche va dans la corbeille");
        bin.Restore("Contact", zoe.Id);
        Check(contacts.GetById(zoe.Id) is not null, "carnet : restaurée depuis la corbeille");
    }

    // Collections' « Envies » (WishItem) and Art › Inspirations (Inspiration): add, move, done, bin.
    {
        var wishes = new WishItemRepository(factory);
        var watch = new WatchlistItemRepository(factory);
        var artworks = new ArtworkRepository(factory);
        var read = new WishItem { List = WishLists.Read, Title = "Tower Dungeon", Kind = WishLists.Manga, Priority = 3, CoverImagePath = "media\\covers\\tower.jpg" };
        wishes.Add(read);
        var game = new WishItem { List = WishLists.Play, Title = "Outer Wilds", Kind = WishLists.JeuVideo };
        wishes.Add(game);
        var buy = new WishItem { List = WishLists.Buy, Title = "Nana", Kind = WishLists.Manga };
        wishes.Add(buy);
        Check(wishes.GetByList(WishLists.Read).Single().CreatedAt.Length > 0 && wishes.GetByList(WishLists.Buy).Count == 1,
            "envies : chaque liste garde les siennes, avec leur date de création (clé de synchro)");
        var workId = wishes.MoveToCollections(read, Tier.A);
        var work = workId is int w ? artworks.GetById(w) : null;
        Check(work is { Category: ArtworkCategory.Anime, Tier: Tier.A, CoverImagePath: "media\\covers\\tower.jpg" } && wishes.GetById(read.Id) is null,
            "envies : « Lu ✓ » sur un manga le range dans Anime/manga avec sa couverture, la ligne part (pas la corbeille)");
        var gameWork = wishes.MoveToCollections(game, Tier.B);
        Check(gameWork is int g && artworks.GetById(g)?.Category == ArtworkCategory.VideoGame, "envies : « Joué ✓ » range le jeu dans Jeux vidéo");
        var gameWorks = artworks.GetByCategory(ArtworkCategory.VideoGame).Count(a => a.Title == "Outer Wilds");
        Check(wishes.MoveToCollections(game, Tier.A) is null && artworks.GetByCategory(ArtworkCategory.VideoGame).Count(a => a.Title == "Outer Wilds") == gameWorks,
            "envies : « Joué ✓ » sur une envie déjà rangée (autre appareil) n'ajoute pas une seconde œuvre");
        Check(wishes.MoveToCollections(buy, Tier.B) is null && wishes.GetById(buy.Id) is not null, "envies : « Acheté ✓ » ne range rien dans Collections");
        wishes.MoveToList(buy.Id, WishLists.Read);
        Check(wishes.GetByList(WishLists.Read).Any(x => x.Id == buy.Id && x.Kind == WishLists.Manga), "envies : acheté, le manga passe dans « À lire »");
        wishes.Delete(buy.Id);
        Check(wishes.GetByList(WishLists.Read).All(x => x.Id != buy.Id) && bin.List().Any(e => e.Table == "WishItem" && e.Kind == "Envie" && e.Detail == "À lire"),
            "envies : supprimée, elle va dans la corbeille (« Envie », sa liste dessous)");
        bin.Restore("WishItem", buy.Id);
        Check(wishes.GetById(buy.Id) is not null, "envies : restaurée depuis la corbeille");
        wishes.Delete(buy.Id);
        bin.Purge("WishItem", buy.Id);

        var series = new WatchlistItem { Title = "Sparks of Tomorrow", Category = WatchlistCategory.Series, AddedAt = DateTime.Now };
        series.Id = watch.Add(series);
        var seenId = watch.MoveToCollections(series, Tier.S);
        Check(seenId is int sid && artworks.GetById(sid)?.Category == ArtworkCategory.TvSeries, "à voir : « Vu ✓ » sur une série la range dans Séries");
        var seriesWorks = artworks.GetByCategory(ArtworkCategory.TvSeries).Count(a => a.Title == "Sparks of Tomorrow");
        Check(watch.MoveToCollections(series, Tier.A) is null && artworks.GetByCategory(ArtworkCategory.TvSeries).Count(a => a.Title == "Sparks of Tomorrow") == seriesWorks,
            "à voir : « Vu ✓ » sur une ligne déjà rangée (autre appareil) n'ajoute pas une seconde œuvre");
        var anime = new WatchlistItem { Title = "Rampart of Ice", Category = WatchlistCategory.Anime, AddedAt = DateTime.Now };
        anime.Id = watch.Add(anime);
        Check(watch.GetByCategory(WatchlistCategory.Anime).Any(x => x.Title == "Rampart of Ice") && watch.GetByCategory(WatchlistCategory.Film).All(x => x.Title != "Rampart of Ice"),
            "à voir : un anime n'entre pas dans le choix des films (widget)");
        watch.Delete(anime.Id);
        foreach (var id in new[] { workId, gameWork, seenId }) if (id is int a) using (var c = factory.CreateOpenConnection()) Run(c, $"DELETE FROM Artwork WHERE Id = {a}");

        var cards = new InspirationRepository(factory);
        var quote = new Inspiration { Kind = Inspirations.Quote, Body = "Ce n'est pas le danger\nque j'aime.", Author = "Antoine de Saint-Exupéry", Tags = "enfance, courage" };
        cards.Add(quote);
        Check(cards.GetById(quote.Id) is { Body: "Ce n'est pas le danger\nque j'aime.", Author: "Antoine de Saint-Exupéry" }, "inspirations : le texte est gardé tel quel (retours à la ligne)");
        quote.Title = "Le danger";
        cards.Update(quote);
        Check(cards.GetById(quote.Id)?.Title == "Le danger", "inspirations : modifiée, elle se relit");
        cards.Delete(quote.Id);
        Check(cards.GetById(quote.Id) is null && bin.List().Any(e => e.Table == "Inspiration" && e.Title == "Le danger"), "inspirations : supprimée, elle va dans la corbeille");
        bin.Purge("Inspiration", quote.Id);
    }

    // « Blind test »: the finished games come back as written.
    {
        var games = new BlindTestRepository(factory);
        games.Add(new BlindTestResult(new DateTime(2026, 12, 26, 10, 0, 0), BlindTest.MoodSource("Nuit"), false, 10, 62));
        games.Add(new BlindTestResult(new DateTime(2026, 12, 26, 11, 0, 0), BlindTest.ArtistSource("Léna Orval"), true, 7, 30));
        Check(games.GetAll().SequenceEqual([new(new DateTime(2026, 12, 26, 11, 0, 0), "artist:lena orval", true, 7, 30), new(new DateTime(2026, 12, 26, 10, 0, 0), "mood:Nuit", false, 10, 62)]),
            "blind test : les parties gardées, la dernière d'abord");
        using (var c = factory.CreateOpenConnection()) Run(c, "DELETE FROM BlindTestGame;");
    }

    // « Séance de croquis » (SketchSession, SketchShot): kept with its pictures and its sheet, seen dates, bin.
    {
        var sketches = new SketchRepository(factory);
        var refs = new RefImageRepository(factory);
        using (var c = factory.CreateOpenConnection())
            Run(c, "INSERT INTO RefImage (Id, ImagePath, Title, Author, Source, Note, CreatedAt, Width, Height) VALUES " +
                   "(880001, 'media\\refs\\a.jpg', 'a', '', '', '', '2026-12-01', 1, 1), (880002, 'media\\refs\\b.jpg', 'b', '', '', '', '2026-12-01', 1, 1)");
        var first = sketches.Start(30, "Poses", new DateTime(2026, 12, 20, 10, 0, 0));
        sketches.Seen(first.Id, 880002, 0, new DateTime(2026, 12, 20, 10, 0, 0));
        sketches.Seen(first.Id, 880001, 1, new DateTime(2026, 12, 20, 10, 0, 30));
        var second = sketches.Start(120, "Poses, Plantes", new DateTime(2026, 12, 22, 9, 0, 0));
        sketches.Seen(second.Id, 880001, 0, new DateTime(2026, 12, 22, 9, 0, 0));
        Check(sketches.GetAll().Select(s => s.Id).SequenceEqual([second.Id, first.Id]) && sketches.GetAll()[0] is { Seconds: 120, Boards: "Poses, Plantes", SheetPath: null },
            "croquis : les séances passées, la dernière d'abord");
        Check(sketches.Images()[first.Id].SequenceEqual([880002, 880001]), "croquis : les images dans l'ordre où elles sont passées");
        Check(sketches.LastSeen() is var last && last[880001] == new DateTime(2026, 12, 22, 9, 0, 0) && last[880002] == new DateTime(2026, 12, 20, 10, 0, 0), "croquis : la dernière fois que chaque image a été vue");
        sketches.SetSheet(first.Id, "media\\sketches\\feuille.jpg");
        Check(sketches.GetAll().Single(s => s.Id == first.Id).SheetPath == "media\\sketches\\feuille.jpg", "croquis : la photo de la feuille reste avec la séance");
        bin.Put("SketchSession", first.Id);
        Check(sketches.GetAll().All(s => s.Id != first.Id) && bin.List().Any(e => e.Table == "SketchSession" && e.Title == "Séance du 20/12/2026" && e.Detail == "Poses"), "croquis : supprimée, la séance va dans la corbeille");
        bin.Restore("SketchSession", first.Id);
        Check(sketches.GetAll().Any(s => s.Id == first.Id), "croquis : restaurée depuis la corbeille");
        bin.Put("SketchSession", first.Id);
        bin.Purge("SketchSession", first.Id);
        Check(!sketches.Images()[first.Id].Any() && sketches.Images()[second.Id].Any(), "croquis : vidée de la corbeille, ses lignes partent, pas celles des autres");
        bin.Put("RefImage", 880001);
        bin.Purge("RefImage", 880001);
        Check(!sketches.LastSeen().ContainsKey(880001), "croquis : une image supprimée pour de bon n'y laisse rien");
        using (var c = factory.CreateOpenConnection()) Run(c, "DELETE FROM RefImage WHERE Id >= 880001; DELETE FROM SketchSession; DELETE FROM SketchShot;");
    }

    // The purge waits for a sync of this run when paired (PurgeAllowed).
    var startedAt = new DateTime(2026, 12, 9, 8, 0, 0);
    Check(AkashicBin.PurgeAllowed(false, null, startedAt) && !AkashicBin.PurgeAllowed(true, null, startedAt)
          && !AkashicBin.PurgeAllowed(true, startedAt.AddDays(-2), startedAt) && AkashicBin.PurgeAllowed(true, startedAt.AddMinutes(1), startedAt),
        "corbeille : appareil relié, la purge attend la première synchro réussie de la session");
    SqliteConnection.ClearAllPools(); // pooled on the plain engine: closed before the slot switches engines
}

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
{
    // The slot's own bin: its rows in the slot's database, its files removed through the slot's storage.
    var slotCover = new MediaStorage().ImportCover(picked);
    var slotFactory = new SqliteConnectionFactory();
    using (var c = slotFactory.CreateOpenConnection())
        Exec(c, "INSERT INTO Recipe (Title, Category, Ingredients, Instructions, Notes, Tags, CoverImagePath, CreatedAt, Servings) VALUES ('Profil', '', '', '', '', '', $v, '2026-12-03T10:00:00', 0)", slotCover);
    var slotBin = new AkashicBin(slotFactory);
    slotBin.Put("Recipe", 1);
    Check(slotBin.List() is [{ Title: "Profil" }] && new RecipeRepository(slotFactory).GetAll().Count == 0 && File.Exists(MediaStorage.ResolveFullPath(slotCover)),
        "slot: its own bin, the cover kept while the recipe waits");
    slotBin.Empty();
    Check(!File.Exists(MediaStorage.ResolveFullPath(slotCover)) && slotBin.Count() == 0, "slot: emptying its bin removes the keyed cover file");
}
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

// Ladder: rows in the slot's database, pictures as slot files only.
{
    var ladder = new LadderRepository(new SqliteConnectionFactory());
    var t0 = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    var gameId = ladder.StartGame(marker, "outils", "", LadderState.New(t0));
    var second = ladder.StartGame("autre", "outils", "Pièces", LadderState.New(t0));
    Check(ladder.Current()?.Id == second && ladder.Games().Count == 2, "slot ladder: a new game becomes the current one, the old one stays");
    var cake = ladder.SavePreset("Gâteau", "un gâteau", "cuisine", "");
    ladder.SavePreset("Arbre", "un arbre", "jardin", "les feuilles");
    var again = ladder.SavePreset(" gâteau ", "un gâteau géant", "pâtisserie", "la cerise");
    var kept = ladder.Presets();
    Check(again == cake && kept.Count == 2 && kept[0].Name == "Arbre" && kept[1] is { Subject: "un gâteau géant", ToolTheme: "pâtisserie", Hint: "la cerise", Name: "gâteau" },
        "slot ladder: saved games by name, the same name (case ignored) written over");
    ladder.DeletePreset(cake);
    Check(ladder.Presets() is [{ Name: "Arbre" }] && ladder.Games().Count == 2, "slot ladder: a saved game deleted, the games stay");
    ladder.AddStages(second, Enumerable.Range(1, 15).Select(i => ($"É{i}", $"p{i}")).ToList());
    ladder.AddStages(second, Enumerable.Range(1, 15).Select(i => ("x", "y")).ToList());
    ladder.AddTier(second, 0, Enumerable.Range(0, 5).Select(i => ($"T{i}", $"i{i}")).ToList());
    var tools = ladder.Tools(second);
    Check(ladder.Stages(second).Count == 15 && ladder.Stages(second)[0].Name == "É1" && LadderRepository.ToolCount(tools) == 5, "slot ladder: stages and a tier written once");
    var shotBytes = RandomNumberGenerator.GetBytes(40_000).Concat(markerBytes).ToArray();
    var shotPath = LadderRepository.StorePicture(shotBytes);
    var shotFull = MediaStorage.ResolveFullPath(shotPath);
    Check(shotPath.StartsWith(LadderRepository.Folder) && shotFull.StartsWith(slotFolder) && SlotFile.HasHeader(shotFull)
          && !Contains(File.ReadAllBytes(shotFull), markerBytes) && !Path.GetFileName(shotFull).Contains('.')
          && MediaStorage.ReadAllBytes(shotPath).AsSpan().SequenceEqual(shotBytes), "slot ladder: a picture is a keyed SlotFile, nothing in clear");
    Check(ladder.AddShot(second, 0, 1, shotPath), "slot ladder: picture recorded");
    var twin = LadderRepository.StorePicture(shotBytes);
    Check(!ladder.AddShot(second, 0, 1, twin) && !File.Exists(MediaStorage.ResolveFullPath(twin)) && ladder.Shots(second, 0).Count == 1,
        "slot ladder: a stage that already has its picture keeps it, the extra file is removed");
    ladder.SetStageName(second, 0, 1, "Troisième étage");
    ladder.SetStageName(second, 0, 2, "Étage 2"); // no picture yet: waits
    var bare = ladder.Untitled(DateTime.MinValue);
    Check(ladder.Stages(second)[0].Name == "Autre" && bare is { Round: 0, Stages: [{ Position: 1 }] } && bare.Value.Game.Id == second,
        "slot ladder: a picture called by its floor is found, to be given a title");
    ladder.SetStageName(second, 0, 1, "É1 sur un quai");
    ladder.SetStageName(second, 0, 2, "É2 sur un quai");
    Check(ladder.Stages(second)[0].Name == "É1 sur un quai" && ladder.Untitled(DateTime.MinValue) is null, "slot ladder: its title written, nothing is left to ask");
    var oldTitle = ladder.Untitled(DateTime.MaxValue);
    ladder.Titled(second, 0, 1, false);
    ladder.Titled(second, 0, 1, false);
    var titleAgain = ladder.Untitled(DateTime.MaxValue);
    ladder.Titled(second, 0, 1, false);
    Check(oldTitle is { Stages: [{ Position: 1 }] } && titleAgain is not null && ladder.Untitled(DateTime.MaxValue) is null, "slot ladder: the title of an older game is asked again, three times at most when none comes");
    ladder.SetStageName(second, 0, 1, "Concentration");
    Check(ladder.Untitled(DateTime.MaxValue) is null, "slot ladder: a picture whose title was asked for is never asked again, whatever it says");
    ladder.SetStageName(second, 0, 1, "É1 sur un quai");
    ladder.SetIcon(tools[0].Id, LadderRepository.StorePicture(shotBytes));
    ladder.SetCurrency(second, "Grains");
    var state = LadderState.New(t0);
    LadderMath.Advance(state, 5, 600);
    ladder.SaveState(second, state);
    Check(ladder.Current() is { Currency: "Grains" } g && LadderState.FromJson(g.State, t0).ToJson() == state.ToJson() && ladder.Tools(second)[0].IconPath.Length > 0,
        "slot ladder: state, currency and icon read back");
    var conquest = ConquestRun.New(5);
    var third = ladder.StartConquest("une conquête", conquest);
    Check(ladder.Current()?.Id == second && ladder.CurrentConquest()?.Id == third, "slot ladder: a conquest and a 15-floor game are each current");
    var older = ConquestRun.FromJson(conquest.ToJson())!;
    conquest.WinBoard(80, 20);
    Check(ladder.SaveConquest(third, conquest) && !ladder.SaveConquest(third, older) && ladder.Coins() == 80 + 60 + 30
          && ConquestRun.FromJson(ladder.CurrentConquest()!.State)!.ToJson() == conquest.ToJson(), "slot ladder: a conquest saved, never by an older copy; its coins count");
    ladder.AddShot(third, 0, 1, LadderRepository.StorePicture(shotBytes));
    ladder.AddShot(third, 0, 5, LadderRepository.StorePicture(shotBytes)); // made, not won
    var mine = ladder.Collection();
    Check(mine is [{ Rank: "D", Shot.Stage: 1 }] && mine[0].Game.Id == third, "slot ladder: the collection holds the pictures won only");
    var thief = ladder.StartOfKind("x", "{\"kind\":\"essai\",\"coins\":-50,\"gone\":[" + System.Text.Json.JsonSerializer.Serialize(mine[0].Shot.ImagePath) + "]}");
    Check(ladder.Coins() == 120 && ladder.Collection().Count == 0 && ladder.Current("essai")?.Id == thief && ladder.CurrentConquest()?.Id == third && ladder.Current()?.Id == second,
        "slot ladder: a game of another kind spends coins and takes a picture out, each kind keeps its current game");
    ladder.SaveOfKind(thief, "{\"kind\":\"essai\",\"gone\":[]}");
    Check(ladder.Coins() == 170 && ladder.Collection().Count == 1, "slot ladder: given back, the picture is in the collection again");
    var before = File.Exists(MediaStorage.ResolveFullPath(mine[0].Shot.ImagePath));
    Check(ladder.SellPicture(mine[0].Shot.ImagePath) == 10 && ladder.Coins() == 180 && ladder.Collection().Count == 0 && ladder.SellPicture(mine[0].Shot.ImagePath) == 0 && ladder.Coins() == 180
          && before && !File.Exists(MediaStorage.ResolveFullPath(mine[0].Shot.ImagePath)) && ladder.Shots(third) is [{ Stage: 5 }], "slot ladder: a picture sold once only, deleted for good with its file, the others stay");
    var auction = AuctionSale.New(3);
    var fourth = ladder.StartOfKind("une vente", auction.ToJson());
    var stale = AuctionSale.FromJson(auction.ToJson())!;
    auction.Open();
    Check(ladder.SaveAuction(fourth, auction) && !ladder.SaveAuction(fourth, stale) && ladder.Current(AuctionSale.Kind)?.State == auction.ToJson(), "slot ladder: a sale saved, never by an older copy");
    // The base: made at the first count, then a board won frees a hostage of its rank.
    Check(BaseLedger.Find(ladder) is null && BaseLedger.Settle(ladder) && !BaseLedger.Settle(ladder) && BaseLedger.Find(ladder) is { Base.Attacks: 0 }, "slot base: made once, nothing to count twice");
    var winsBefore = conquest.Wins.Count;
    conquest.GoOn();
    conquest.WinBoard(76, 10);
    ladder.SaveConquest(third, conquest);
    var bought = ladder.Shots(third).First(s => s.Stage == 5).ImagePath;
    var held = ChessRun.FromJson(ChessRun.New(4).ToJson().Replace("\"held\":[]", "\"held\":[2]").Replace("\"gone\":[]", "\"gone\":[" + System.Text.Json.JsonSerializer.Serialize(bought) + "]"))!;
    var fifth = ladder.StartOfKind("une série", held.ToJson());
    Check(winsBefore == 1 && ladder.Collection().Count == 0 && BaseLedger.Missing(ladder) is [{ Rank: "C", Stolen: false }], "slot base: the chess hold a picture");
    var purse = ladder.Coins();
    Check(BaseLedger.Settle(ladder) && BaseLedger.Missing(ladder).Count == 0 && ladder.Collection().Count == 1, "slot base: a board of its rank won brings it back");
    ladder.SaveOfKind(fifth, held.ToJson());
    Check(ChessLedger.Ransom(ladder, bought, "C") && !ChessLedger.Ransom(ladder, bought, "C") && ladder.Coins() == purse - 50 && ladder.Collection().Count == 1, "slot base: ransomed once, for its price");
    Check(!BaseLedger.Change(ladder, (b, coins) => b.BuySafe(99)) && BaseLedger.Change(ladder, (b, coins) => b.BuySafe(coins)) && ladder.Coins() == purse - 150, "slot base: a place in the safe is paid from the common purse");
    Check(ladder.Gallery().Count == 2, "slot ladder: the gallery lists games that have pictures");
    // A conquest given up: its three pictures come back in a special sale; bought, one is in the collection and stays at its place.
    var lostRun = ConquestRun.New(9);
    lostRun.Stop();
    var lostGame = ladder.StartConquest("une vente", lostRun);
    foreach (var stage in new[] { 1, 5, 15 }) ladder.AddShot(lostGame, 0, stage, LadderRepository.StorePicture([1, 2, 3]));
    var waiting = ladder.Finds();
    BaseLedger.Settle(ladder);
    var clock = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    Check(BaseLedger.Find(ladder)!.Value.Base.SaleIsOpen(clock) && BaseLedger.StartSpecial(ladder, "une vente") && !BaseLedger.StartSpecial(ladder, "une vente") && BaseLedger.Find(ladder)!.Value.Base.SaleOpens is 0 or > 0,
        "slot ladder: the first special sale opens at once, and is gone to once");
    var specialGame = ladder.Current(AuctionSale.Kind)!.Id;
    var special = AuctionSale.FromJson(ladder.Current(AuctionSale.Kind)!.State)!;
    Check(ladder.Finds().All(f => special.Finds.All(s => s.Path != f.Path)), "slot ladder: the lots on sale no longer wait");
    var had = ladder.Collection().Count;
    special.Open();
    for (var i = 0; i < 100 && special.Phase == AuctionSale.Bidding; i++) special.RaiseBid(100000, true);
    ladder.SaveAuction(specialGame, special);
    Check(waiting.Count >= 3 && had == ladder.Collection().Count - 1 && ladder.Collection().Any(p => p.Shot.ImagePath == special.Finds[0].Path && p.Rank == special.Finds[0].Rank)
          && ladder.Finds().All(f => f.Path != special.Finds[0].Path), $"slot ladder: a picture not won, bought in a special sale ({waiting.Count}, {had})");
    // Home early: what the collectors took is with them, ransomed or stolen back.
    special.Stop();
    ladder.SaveAuction(specialGame, special);
    var theirs = ladder.Held();
    ladder.AddOfKind(GameState.Start + "gift\",\"coins\":5000,\"won\":[]}");
    var (rich, owned) = (ladder.Coins(), ladder.Collection().Count);
    Check(theirs.Count == special.Results.Skip(1).Count(r => r.Buyer >= 0) && theirs.Count > 0 && ladder.Finds().All(f => theirs.All(h => h.Path != f.Path)), $"slot ladder: the collectors hold what they bought ({theirs.Count})");
    Check(ladder.PayRansom(theirs[0].Path) && !ladder.PayRansom(theirs[0].Path) && ladder.Coins() == rich - AuctionRansom.Price(theirs[0].Rank) && ladder.Collection().Count == owned + 1 && ladder.Current(AuctionSale.Kind)!.Id == specialGame,
        "slot ladder: a picture ransomed from a collector, once");
    // A sale missed: its closing hour is long past.
    var late = ConquestRun.New(10);
    late.Stop();
    var lateGame = ladder.StartConquest("une autre", late);
    foreach (var stage in new[] { 1, 5 }) ladder.AddShot(lateGame, 0, stage, LadderRepository.StorePicture([1, 2, 3]));
    BaseLedger.Settle(ladder);
    var (baseId, planned) = BaseLedger.Find(ladder)!.Value;
    ladder.SaveOfKind(baseId, System.Text.RegularExpressions.Regex.Replace(planned.ToJson(), "\"opens\":\\d+,\"closes\":\\d+", $"\"opens\":{clock - 90000},\"closes\":{clock - 60000}"));
    Check(BaseLedger.Settle(ladder) && ladder.Held() is { Count: > 0 } && ladder.Current(AuctionSale.Kind)!.Id == specialGame && BaseLedger.Find(ladder)!.Value.Base is { Unread: > 0 } b1 && (b1.SaleOpens == 0 || b1.SaleOpens > clock - 60000),
        "slot ladder: a sale missed went on without the player");
    var target = ladder.Held()[0];
    Check(ladder.StartRaid(target.Who) && !ladder.StartRaid(target.Who) && Raid.FromJson(ladder.Current(Raid.Kind)!.State) is { Closed: false } raid && raid.Paths.Contains(target.Path) && raid.House.Leave() && ladder.SaveRaid(ladder.Current(Raid.Kind)!.Id, raid)
          && ladder.Held().Any(h => h.Path == target.Path), "slot ladder: into a collector's house, out with nothing");
    // An ordinary sale left after its first lots: those bought are with the collectors, the others wait; a ransom brings one to the collection.
    var usual = AuctionSale.New(77);
    var usualGame = ladder.StartOfKind("une vente", usual.ToJson());
    foreach (var stage in usual.Stages()) ladder.AddShot(usualGame, 0, stage, LadderRepository.StorePicture([1, 2, 3]));
    string LotPath(int lot) => ladder.Shots(usualGame).First(s => s.Stage == usual.Stage(lot)).ImagePath;
    for (var lot = 1; lot <= 4; lot++) { usual.Open(); usual.Leave(); if (lot < 4) usual.GoOn(); }
    usual.Stop();
    ladder.SaveAuction(usualGame, usual);
    var buyers = Enumerable.Range(1, 4).Where(l => usual.Results[l - 1].Buyer >= 0).ToList();
    var waits = Enumerable.Range(1, 6).Except(buyers).ToList();
    var (heldNow, findsNow) = (ladder.Held(), ladder.Finds());
    Check(usual.IsOver && buyers.Count > 0 && buyers.All(l => heldNow.Any(h => h.Path == LotPath(l) && h.Rank == usual.Rank(l) && h.Who == usual.Results[l - 1].Buyer)) && waits.All(l => findsNow.Any(f => f.Path == LotPath(l) && f.Rank == usual.Rank(l)) && heldNow.All(h => h.Path != LotPath(l)))
          && findsNow.All(f => buyers.All(l => f.Path != LotPath(l))), $"slot ladder: the lots of an ordinary sale lost or left behind ({buyers.Count}, {waits.Count})");
    var lots = ladder.Collection().Count;
    Check(ladder.PayRansom(LotPath(buyers[0])) && ladder.Collection().Count == lots + 1 && ladder.Collection().Any(p => p.Shot.ImagePath == LotPath(buyers[0]) && p.Rank == usual.Rank(buyers[0])) && ladder.Held().All(h => h.Path != LotPath(buyers[0])),
        "slot ladder: a lot lost in an ordinary sale, ransomed, is in the collection");
    foreach (var shot in ladder.Shots(usualGame).Where(s => s.ImagePath != LotPath(buyers[0])).ToList()) ladder.DeleteShots([shot]);
    Check(ladder.Held().Count == heldNow.Count - buyers.Count && ladder.Finds().Count == findsNow.Count - waits.Count, "slot ladder: pictures deleted are no longer held nor wait");
    var dbAll = File.ReadAllBytes(AppPaths.DatabasePath);
    Check(!Contains(dbAll, markerBytes), "slot ladder: the subject is not in clear in the database file");
}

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
            TakenDate TEXT, Tags TEXT NOT NULL DEFAULT '', IsFavorite INTEGER NOT NULL DEFAULT 0, AlbumId INTEGER, ImportedAt TEXT NOT NULL, VersionOfId INTEGER);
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
        INSERT INTO Photo (ImagePath, Title, Description, TakenDate, Tags, IsFavorite, AlbumId, ImportedAt, VersionOfId)
            VALUES ('media\archive\a.jpg.edit-1a2b3c4d.jpg', 'Plage {marker}', 'desc', '2026-07-14T10:00:00', 'mer', 1, 1, '2026-07-15T00:00:00', 2);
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
    Check(Scalar(c, $"SELECT COUNT(*) FROM Photo WHERE Id = {slotId} AND VersionOfId IS NULL") is 1L,
        "intake: its link to the picture it came from (a default-root id) is not carried into the slot");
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
{
    // A moved video takes the PC's poster of it (cache\posters, keyed by path, length and date) with it.
    var videoFull = Path.Combine(normalRoot, @"media\archive\v.mp4");
    File.WriteAllBytes(videoFull, RandomNumberGenerator.GetBytes(4096));
    var poster = VideoFrames.PosterCacheFile(normalRoot, videoFull)!;
    Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
    File.WriteAllBytes(poster, [1, 2, 3]);
    long videoId;
    using (var n = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = normalDb, Pooling = false }.ToString()))
    {
        n.Open();
        using var ins = n.CreateCommand();
        ins.CommandText = @"INSERT INTO Photo (ImagePath, Title, ImportedAt) VALUES ('media\archive\v.mp4', 'Vidéo', '2026-07-17T00:00:00'); SELECT last_insert_rowid();";
        videoId = (long)ins.ExecuteScalar()!;
    }
    var videoMove = intake.MovePhotosAsync([(int)videoId], hubUp).GetAwaiter().GetResult();
    Check(videoMove.Moved == 1 && !File.Exists(videoFull) && !File.Exists(poster) && poster.StartsWith(Path.Combine(normalRoot, "cache", "posters")),
        "intake: a moved video's poster cache file is deleted with it");
}
SqliteConnection.ClearAllPools();
var normalFilesAfter = Directory.EnumerateFiles(normalRoot, "*", SearchOption.AllDirectories).ToList();
Check(normalFilesAfter.All(normalFilesBefore.Contains), "intake: nothing new written under the default root (only deletions)");
Check(!Contains(File.ReadAllBytes(normalDb), markerBytes),
    "intake: nothing of the moved items left readable in the default database file (deleted content overwritten)");
try { Directory.Delete(normalRoot, true); } catch (IOException) { }

// ---- Files kept on the hub only (SlotObjects): a real hub in this process, throw-away data ----
var hubDir = Path.Combine(Path.GetTempPath(), "akashic-storage-smoke-hub-" + Guid.NewGuid().ToString("N"));
var hubApp = AkashicRecords.Hub.HubApp.Build(new[] { "--Logging:LogLevel:Default=Warning" }, new AkashicRecords.Hub.HubOptions
{
    DataDir = hubDir, Url = "http://127.0.0.1:0", EntityTypes = ["Recipe"], ComputeHubModels = "", Downloads = false, Compute = false,
});
await hubApp.StartAsync();
try
{
    var hubUrl = hubApp.Urls.First();
    var hubStore = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<AkashicRecords.Hub.HubStore>(hubApp.Services);
    var paired = await SyncSettings.PairAsync(new SyncSettings(), hubUrl, hubStore.CreatePairCode(10), "smoke");
    using var cache = new CacheClient(hubUrl, paired.Token, key.CacheKeys, "smoke");
    SlotObjects.Configure(cache);
    // Files this test means as finished are dated a minute back by hand; anything newer is "still being written",
    // however slow the run (the product waits 2 s, which a slow machine can exceed between two steps here).
    SlotObjects.SettleTime = TimeSpan.FromSeconds(30);
    byte[] Preview(byte[] picture) => Encoding.UTF8.GetBytes("preview of " + picture.Length);
    SlotObjects.MakeThumbnail = Preview;

    var picRel = new MediaStorage().ImportArchivePhoto(picked);
    var picFull = MediaStorage.ResolveFullPath(picRel);
    var picName = SlotObjects.NameOf(picFull)!;
    Check(File.Exists(picFull) && !Contains(File.ReadAllBytes(picFull), markerBytes), "hub-only: a new slot file waits on disk, encrypted");
    var fresh = await SlotObjects.RunPassAsync();
    Check(fresh.Sent == 0 && File.Exists(picFull), "hub-only: a file still being written is left for the next pass");
    File.SetLastWriteTimeUtc(picFull, DateTime.UtcNow.AddMinutes(-1));
    var pass = await SlotObjects.RunPassAsync();
    Check(pass.Error is null && pass.Sent == 1, "hub-only: uploaded (" + (pass.Error ?? pass.Sent + " sent") + ")");
    var held = await cache.HeadAsync(picName);
    Check(held is { } hh && hh.Size > pictureBytes.Length, "hub-only: the hub holds it (size and hash checked before deleting)");
    Check(!File.Exists(picFull), "hub-only: local copy gone");
    Check(DataFiles.Exists(picFull) && MediaStorage.ListStored(@"media\archive\", "").Contains(picRel), "hub-only: still listed and seen as existing");
    SlotObjects.ClearMemory();
    Check(MediaStorage.ReadAllBytes(picRel).AsSpan().SequenceEqual(pictureBytes), "hub-only: read back from the hub into memory, decrypted");
    using (var s = MediaStorage.OpenRead(picRel))
    {
        s.Position = 100_000;
        var part = new byte[1000];
        s.ReadExactly(part);
        Check(part.AsSpan().SequenceEqual(pictureBytes.AsSpan(100_000, 1000)), "hub-only: seekable stream from memory");
    }
    Check(SlotObjects.ReadThumbnail(picFull) is { } thumb && thumb.SequenceEqual(Preview(pictureBytes)), "hub-only: its small preview is on the hub too");
    Check(SlotObjects.PlainLength(picFull) == pictureBytes.Length, "hub-only: content size known without fetching");
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    var hubFiles = Directory.EnumerateFiles(hubDir, "*", SearchOption.AllDirectories)
        .Select(f => { using var st = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var b = new byte[st.Length]; st.ReadExactly(b); return b; }).ToList();
    Check(hubFiles.All(b => !Contains(b, markerBytes) && !Contains(b, Encoding.UTF8.GetBytes("media/archive")) && !Contains(b, Encoding.UTF8.GetBytes(@"media\archive"))),
        "hub-only: no plaintext content nor path in the hub's files");

    // An edit copies a hub-only original: the copy waits on disk, then goes to the hub too.
    var copyRel = Path.Combine("media", "archive", Path.GetFileNameWithoutExtension(picRel) + ".edit-1.jpg");
    MediaStorage.CopyStored(picRel, copyRel);
    var copyFull = MediaStorage.ResolveFullPath(copyRel);
    Check(File.Exists(copyFull), "hub-only: copy of a hub-only file written locally from memory");
    File.SetLastWriteTimeUtc(copyFull, DateTime.UtcNow.AddMinutes(-1));
    await SlotObjects.RunPassAsync();
    Check(!File.Exists(copyFull) && MediaStorage.ReadAllBytes(copyRel).AsSpan().SequenceEqual(pictureBytes), "hub-only: the copy is sent, then read from the hub");

    // Deleting: the hub's copy and preview go at the next pass.
    MediaStorage.DeleteFile(picRel);
    Check(!DataFiles.Exists(picFull), "hub-only: a deleted file is gone at once here");
    var gone = await SlotObjects.RunPassAsync();
    Check(gone.Removed == 2 && await cache.HeadAsync(picName) is null && await cache.HeadAsync(SlotObjects.ThumbName(picRel)) is null,
        "hub-only: its object and its preview are deleted on the hub");

    // Files the slot already held on disk before this version (the intake's pictures, the covers above): sent, then gone here.
    var waiting = MediaStorage.ListStored(@"media\photos\", "").Concat(MediaStorage.ListStored(@"media\archive\", "")).Concat(MediaStorage.ListStored(@"media\covers\", ""))
        .Select(MediaStorage.ResolveFullPath).Where(File.Exists).ToList();
    foreach (var f in waiting) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-1));
    var earlier = await SlotObjects.RunPassAsync();
    Check(waiting.Count > 0 && earlier.Sent == waiting.Count && waiting.All(f => !File.Exists(f) && DataFiles.Exists(f)),
        $"hub-only: files kept on disk by an earlier version are sent then removed ({earlier.Sent}/{waiting.Count})");

    // Videos: sent streamed, read back by ranges (never whole in memory), poster frame as their preview, served on the
    // loopback with Range for the player.
    VideoFrames.Override = Environment.GetEnvironmentVariable("AKASHIC_HUB_FFMPEG");
    var withTool = VideoFrames.Ffmpeg is not null;
    var videoDir = Path.Combine(Path.GetTempPath(), "akashic-storage-smoke-video-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(videoDir);
    var videoSource = Path.Combine(videoDir, "film.mp4");
    if (withTool)
    {
        // A real video, its index (moov) at its end as cameras write them: ffmpeg cannot read it through a pipe.
        var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(VideoFrames.Ffmpeg!,
            $"-v error -y -f lavfi -i testsrc=size=960x540:rate=25 -t 2 -vf noise=alls=60:allf=t -c:v mpeg4 -q:v 2 -pix_fmt yuv420p \"{videoSource}\"") { UseShellExecute = false })!;
        make.WaitForExit();
    }
    if (!File.Exists(videoSource) || new FileInfo(videoSource).Length < SlotObjects.LargeObject)
    {
        if (withTool) Console.WriteLine("(ffmpeg made a small video: padding a random one instead)");
        withTool = false;
        var random = new byte[20 * 1024 * 1024];
        new Random(7).NextBytes(random);
        File.WriteAllBytes(videoSource, random);
    }
    if (!withTool) Console.WriteLine("(AKASHIC_HUB_FFMPEG absent: video posters not checked)");
    var videoBytes = File.ReadAllBytes(videoSource);
    using (var vs = File.OpenRead(videoSource)) Check(!withTool || !VideoFrames.ReadableFromStart(vs), "video: index at the end detected (not readable through a pipe)");

    var videoRel = new MediaStorage().ImportArchivePhoto(videoSource);
    var videoFull = MediaStorage.ResolveFullPath(videoRel);
    Check(MediaKinds.IsVideo(videoRel) && File.Exists(videoFull) && SlotFile.HasHeader(videoFull), "video: imported as a picture would be, encrypted, waiting to be sent");
    if (withTool)
    {
        var poster = VideoFrames.PosterOfStored(videoFull, 320);
        Check(poster is { Length: > 500 } && poster[0] == 0xFF && poster[1] == 0xD8 && !LocalMediaServer.Running,
            "video: poster frame made from the encrypted file (through the loopback server, closed after)");
    }
    if (withTool)
    {
        // Index first ("fast start"): ffmpeg reads it from its standard input.
        var small = Path.Combine(videoDir, "court.mp4");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(VideoFrames.Ffmpeg!,
            $"-v error -y -f lavfi -i testsrc=size=320x240:rate=25 -t 2 -pix_fmt yuv420p -movflags +faststart \"{small}\"") { UseShellExecute = false })!.WaitForExit();
        var smallRel = new MediaStorage().ImportJournalPhoto(small);
        var smallFull = MediaStorage.ResolveFullPath(smallRel);
        bool fromStart;
        using (var ss = DataFiles.OpenRead(smallFull)) fromStart = VideoFrames.ReadableFromStart(ss);
        var smallPoster = VideoFrames.PosterOfStored(smallFull, 320);
        Check(fromStart && smallPoster is { Length: > 300 } && smallPoster[0] == 0xFF && !LocalMediaServer.Running, "video: index first -> poster through a pipe");
        MediaStorage.DeleteFile(smallRel);
    }
    SlotObjects.MakeVideoPoster = f => VideoFrames.PosterOfStored(f, 320);
    File.SetLastWriteTimeUtc(videoFull, DateTime.UtcNow.AddMinutes(-1));
    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    var videoPass = await SlotObjects.RunPassAsync();
    var allocatedSend = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
    Check(videoPass.Error is null && videoPass.Sent == 1 && !File.Exists(videoFull) && DataFiles.Exists(videoFull),
        "video: sent to the hub, checked, local copy gone (" + (videoPass.Error ?? videoPass.Sent + " sent") + ")");
    Check(allocatedSend < videoBytes.Length / 2, $"video: sent streamed ({allocatedSend / (1024 * 1024)} MB allocated for {videoBytes.Length / (1024 * 1024)} MB, hub included)");
    SlotObjects.ClearMemory();
    allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    var rangesMatch = true;
    using (var s = MediaStorage.OpenRead(videoRel))
    {
        rangesMatch &= s.Length == videoBytes.Length;
        foreach (var offset in new long[] { videoBytes.Length / 2, 65_530, videoBytes.Length - 5000, 0 })
        {
            s.Position = offset;
            var part = new byte[Math.Min(200_000, videoBytes.Length - (int)offset)];
            s.ReadExactly(part);
            rangesMatch &= part.AsSpan().SequenceEqual(videoBytes.AsSpan((int)offset, part.Length));
        }
    }
    var allocatedRead = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
    Check(rangesMatch, "video: read back from the hub at any position, decrypted");
    Check(allocatedRead < 12 * 1024 * 1024, $"video: only the ranges read are fetched ({allocatedRead / (1024 * 1024)} MB allocated)");
    if (withTool)
        Check(SlotObjects.ReadThumbnail(videoFull) is { } vthumb && vthumb[0] == 0xFF && vthumb[1] == 0xD8, "video: its preview on the hub is its poster frame");

    var url = LocalMediaServer.Register(() => MediaStorage.OpenRead(videoRel), MediaKinds.VideoContentType(videoRel), ".mp4");
    using (var http = new HttpClient())
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1_000_000, 1_000_999);
        var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();
        Check(url.StartsWith("http://127.0.0.1:") && response.StatusCode == System.Net.HttpStatusCode.PartialContent
              && response.Content.Headers.ContentRange?.Length == videoBytes.Length && body.AsSpan().SequenceEqual(videoBytes.AsSpan(1_000_000, 1000)),
            "video: loopback server answers a range (206) with the decrypted bytes");
        var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        Check(head.Content.Headers.ContentLength == videoBytes.Length && head.Headers.AcceptRanges.Contains("bytes"), "video: loopback server gives the size and accepts ranges");
        var wrongToken = url[..(url.IndexOf("/", 8) + 1)] + new string('0', 32) + "/v.mp4";
        Check((await http.GetAsync(wrongToken)).StatusCode == System.Net.HttpStatusCode.NotFound, "video: another token -> 404");
    }
    LocalMediaServer.Unregister(url);
    Check(!LocalMediaServer.Running, "video: the loopback server stops with its last URL");
    MediaStorage.DeleteFile(videoRel);
    var videoGone = await SlotObjects.RunPassAsync();
    Check(videoGone.Removed >= 1 && !DataFiles.Exists(videoFull), "video: deleted, on the hub too");
    try { Directory.Delete(videoDir, true); } catch (IOException) { }

    // Requests for work left in the store by one device for another (SealedJobs): sealed, listed apart from the files.
    var jobMarker = "zz-job-sentence-" + Guid.NewGuid().ToString("N");
    var job = new SealedJob(SealedJobs.NewId(), "edit", "Photo", "sync-1", @"media\archive\x.jpg", jobMarker, MaskText: "le ciel", Erase: true,
        Engine: "kontext", Mask: Convert.ToBase64String(new byte[] { 1, 2, 3 }), AddedAt: "2026-11-29T10:00:00", Device: "smoke");
    var jobName = SealedJobs.NameOf(key.CacheKeys, job.Id);
    var jobBytes = SealedJobs.Seal(key.CacheKeys, job);
    Check(SealedJobs.Open(key.CacheKeys, jobName, jobBytes) == job && !Contains(jobBytes, Encoding.UTF8.GetBytes(jobMarker)), "jobs: sealed round trip, nothing readable");
    Check(SealedJobs.Open(key.CacheKeys, SealedJobs.NameOf(key.CacheKeys, SealedJobs.NewId()), jobBytes) is null, "jobs: refused under another name");
    Check(SealedJobs.Open(ProfileSlotKey.Derive("another passphrase").CacheKeys, jobName, jobBytes) is null, "jobs: refused with another slot's keys");
    await SealedJobs.PutAsync(cache, job);
    var listedJobs = await SealedJobs.ListAsync(cache);
    Check(listedJobs.Count == 1 && listedJobs[0].Name == jobName && listedJobs[0].Job.Prompt == jobMarker && listedJobs[0].Job.Mask == job.Mask,
        "jobs: put in the store, listed and opened by another client of the same slot");
    var jobPass = await SlotObjects.RunPassAsync();
    int JobRows()
    {
        using var jc = new SqliteConnectionFactory().CreateOpenConnection();
        using var cmd = jc.CreateCommand();
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM slot_object WHERE path LIKE 'jobs/%') + (SELECT COUNT(*) FROM file_index WHERE path LIKE 'jobs/%')";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
    Check(jobPass.Error is null && JobRows() == 0, "jobs: not taken for files of the catalogue by a pass");
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    var hubFilesWithJob = Directory.EnumerateFiles(hubDir, "*", SearchOption.AllDirectories)
        .Select(f => { using var st = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var b = new byte[st.Length]; st.ReadExactly(b); return b; }).ToList();
    Check(hubFilesWithJob.All(b => !Contains(b, Encoding.UTF8.GetBytes(jobMarker)) && !Contains(b, Encoding.UTF8.GetBytes("jobs/")) && !Contains(b, Encoding.UTF8.GetBytes("sync-1"))),
        "jobs: no sentence, label nor row id in the hub's files");
    await SealedJobs.PutAsync(cache, job with { Error = "pas de ComfyUI" });
    Check((await SealedJobs.ListAsync(cache)).Single().Job.Error == "pas de ComfyUI", "jobs: written back with an error for the device that asked");
    await cache.DeleteAsync(jobName);
    Check((await SealedJobs.ListAsync(cache)).Count == 0, "jobs: deleted once done");

    // « Espace » (SlotSpace): sizes per kind, items, removal for good, the cache.
    var spacePhotoRel = new MediaStorage().ImportArchivePhoto(picked);
    var spaceJournalRel = new MediaStorage().ImportJournalPhoto(picked);
    long spacePhotoId, spaceEntryId;
    using (var c = new SqliteConnectionFactory().CreateOpenConnection())
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Photo(ImagePath, Title, ImportedAt) VALUES ($p, 'Espace photo', '2026-11-01T10:00:00');
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$p", spacePhotoRel);
        spacePhotoId = (long)cmd.ExecuteScalar()!;
        cmd.Parameters.Clear();
        cmd.CommandText = """
            INSERT INTO JournalEntry(Title, Text, EntryDate, Tags) VALUES ('Espace jour', 'texte', '2026-11-02', '');
            SELECT last_insert_rowid();
            """;
        spaceEntryId = (long)cmd.ExecuteScalar()!;
        cmd.CommandText = "INSERT INTO JournalPhoto(EntryId, ImagePath) VALUES ($e, $p); INSERT INTO Observation(OwnerKind, OwnerId, Subject, Content, CreatedAt) VALUES ('JournalEntry', $e, '', 'obs', '2026-11-02');";
        cmd.Parameters.AddWithValue("$e", spaceEntryId);
        cmd.Parameters.AddWithValue("$p", spaceJournalRel);
        cmd.ExecuteNonQuery();
    }
    var spaceWaiting = SlotSpace.Measure();
    Check(spaceWaiting.Kinds.Single(k => k.Kind == SlotSpace.Kind.Photos).Waiting >= 1
          && spaceWaiting.Kinds.Single(k => k.Kind == SlotSpace.Kind.JournalPictures).Waiting >= 1, "space: new files counted as waiting here, per kind");
    File.SetLastWriteTimeUtc(MediaStorage.ResolveFullPath(spacePhotoRel), DateTime.UtcNow.AddMinutes(-1));
    File.SetLastWriteTimeUtc(MediaStorage.ResolveFullPath(spaceJournalRel), DateTime.UtcNow.AddMinutes(-1));
    var spacePass = await SlotObjects.RunPassAsync();
    var usage = SlotSpace.Measure();
    Check(spacePass.Error is null && usage.Kinds.Single(k => k.Kind == SlotSpace.Kind.Photos) is { OnHub: >= 1, HubBytes: > 0, Waiting: 0 }
          && usage.Kinds.Single(k => k.Kind == SlotSpace.Kind.JournalPictures) is { OnHub: >= 1, Waiting: 0 }
          && usage.DatabaseBytes > 0 && usage.FolderBytes >= usage.DatabaseBytes && usage.MemoryObjects > 0,
        "space: sent files counted on the hub; folder, database and memory measured");
    var spaceItems = SlotSpace.Items();
    var photoItem = spaceItems.SingleOrDefault(i => i.Kind == SlotSpace.Kind.Photos && i.Id == spacePhotoId);
    var entryItem = spaceItems.SingleOrDefault(i => i.Kind == SlotSpace.Kind.JournalPictures && i.Id == spaceEntryId);
    Check(photoItem is { Label: "Espace photo", Date: "2026-11-01", Bytes: > 0 } && entryItem is { Label: "Espace jour", Files: 1, Bytes: > 0 },
        "space: the photo and the journal entry listed with their sizes");

    // A copy left on disk of what the hub holds: « Vider le cache » removes it (and the memory), the file stays readable.
    var leftoverFull = MediaStorage.ResolveFullPath(spacePhotoRel);
    var heldBytes = SlotObjects.Fetch(SlotObjects.NameOf(leftoverFull)!)!;
    File.WriteAllBytes(leftoverFull, heldBytes);
    var (leftFiles, leftBytes) = SlotSpace.ClearCache();
    Check(leftFiles == 1 && leftBytes == heldBytes.Length && !File.Exists(leftoverFull) && SlotObjects.MemoryUse == (0, 0L)
          && MediaStorage.ReadAllBytes(spacePhotoRel).AsSpan().SequenceEqual(pictureBytes), "space: cache cleared, leftover copy removed, file still on the hub");

    var spaceNames = new[] { SlotObjects.NameOf(leftoverFull)!, SlotObjects.NameOf(MediaStorage.ResolveFullPath(spaceJournalRel))! };
    // Earlier versions of the photo: one no row names (goes with it), one kept apart as a photo of its own (stays).
    var spaceOldEdit = spacePhotoRel + ".edit-0000abcd.jpg";
    var spaceKeptEdit = spacePhotoRel + ".edit-0000beef.jpg";
    MediaStorage.WriteBytes(spaceOldEdit, pictureBytes);
    MediaStorage.WriteBytes(spaceKeptEdit, pictureBytes);
    using (var c = new SqliteConnectionFactory().CreateOpenConnection())
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO Photo(ImagePath, Title, ImportedAt) VALUES ($p, 'Gardée à part', '2026-11-01T10:00:00')";
        cmd.Parameters.AddWithValue("$p", spaceKeptEdit);
        cmd.ExecuteNonQuery();
    }
    Check(SlotSpace.UnusedVersions(["media\\archive\\a.jpg.edit-11111111.jpg"],
              (_, _) => ["media\\archive\\a.jpg", "media\\archive\\a.jpg.edit-22222222.from-11111111.jpg", "media\\archive\\a.jpg.edit-33333333.jpg", "media\\archive\\a-x4.jpg"],
              new HashSet<string> { "media/archive/a.jpg.edit-33333333.jpg" })
          .SequenceEqual(["media\\archive\\a.jpg.edit-11111111.jpg", "media\\archive\\a.jpg", "media\\archive\\a.jpg.edit-22222222.from-11111111.jpg"]),
        "space: versions of a root taken, those a row names and other pictures left");
    Check(SlotSpace.DeleteItems([photoItem!, entryItem!]) == 2, "space: two items deleted");
    Check(!DataFiles.Exists(MediaStorage.ResolveFullPath(spaceOldEdit)) && MediaStorage.ListStored(spaceOldEdit[..(spaceOldEdit.LastIndexOfAny(['/', '\\']) + 1)], Path.GetFileName(spaceOldEdit)).Count == 0
          && DataFiles.Exists(MediaStorage.ResolveFullPath(spaceKeptEdit)),
        "space: an earlier version no row names goes with the photo; one kept apart stays");
    using (var c = new SqliteConnectionFactory().CreateOpenConnection())
        Check(Scalar(c, $"SELECT COUNT(*) FROM Photo WHERE Id = {spacePhotoId}") is 0L && Scalar(c, $"SELECT COUNT(*) FROM JournalEntry WHERE Id = {spaceEntryId}") is 0L
              && Scalar(c, $"SELECT COUNT(*) FROM JournalPhoto WHERE EntryId = {spaceEntryId}") is 0L
              && Scalar(c, $"SELECT COUNT(*) FROM Observation WHERE OwnerKind = 'JournalEntry' AND OwnerId = {spaceEntryId}") is 0L,
            "space: rows gone (photo, entry, its pictures, its observation)");
    var spaceGone = await SlotObjects.RunPassAsync();
    Check(spaceGone.Error is null && await cache.HeadAsync(spaceNames[0]) is null && await cache.HeadAsync(spaceNames[1]) is null
          && !DataFiles.Exists(leftoverFull), "space: their files gone from the hub at the next pass");

    // Hub unreachable: no file on disk, a quick failure (callers show a placeholder).
    await hubApp.StopAsync();
    SlotObjects.ClearMemory();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    Check(Throws<FileNotFoundException>(() => MediaStorage.ReadAllBytes(copyRel)) && DataFiles.Exists(copyFull), "hub-only: hub unreachable -> not readable, still listed");
    Check(Throws<FileNotFoundException>(() => MediaStorage.ReadAllBytes(copyRel)) && sw.ElapsedMilliseconds < 15_000 && SlotObjects.Offline, "hub-only: then fails at once for a while");
    var log = string.Join("\n", Directory.EnumerateFiles(Path.Combine(hubDir, "logs")).Select(f => File.ReadAllText(f)));
    Check(!log.Contains(picName) && !log.Contains(key.CacheKeys.StoreId) && log.Contains("/compute/cache/objects"), "hub-only: the hub's log names no object nor store");
    var refused = false;
    try { await SlotSpace.DestroyAsync(cache); } catch (HubException) { refused = true; }
    Check(refused && AppPaths.SlotExists(key) && Directory.EnumerateFiles(slotFolder, "*", SearchOption.AllDirectories).Count() > 1,
        "destroy: hub unreachable -> refused, nothing deleted here");
    SlotObjects.Configure(null);
    SlotObjects.SettleTime = TimeSpan.FromSeconds(2);
}
finally
{
    await hubApp.DisposeAsync();
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { Directory.Delete(hubDir, true); } catch (IOException) { }
}

// Nothing telling in the slot folder
SqliteConnection.ClearAllPools();
var names = Directory.EnumerateFileSystemEntries(slotFolder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(slotFolder, p)).ToList();
Console.WriteLine("slot folder: " + string.Join(", ", names));
Check(names.All(n => !n.Contains('.')), "slot folder: no extension, no readable name");
var everything = names.Select(n => Path.Combine(slotFolder, n)).Where(File.Exists).Select(File.ReadAllBytes);
Check(everything.All(b => !Contains(b, markerBytes)), "slot folder: no plaintext anywhere");

// ---- « Détruire » and a store removed from the other device (SlotSpace), with a second throw-away hub ----
var hubDir2 = Path.Combine(Path.GetTempPath(), "akashic-storage-smoke-hub2-" + Guid.NewGuid().ToString("N"));
var hubApp2 = AkashicRecords.Hub.HubApp.Build(new[] { "--Logging:LogLevel:Default=Warning" }, new AkashicRecords.Hub.HubOptions
{
    DataDir = hubDir2, Url = "http://127.0.0.1:0", EntityTypes = ["Recipe"], ComputeHubModels = "", Downloads = false, Compute = false,
});
await hubApp2.StartAsync();
try
{
    var hubUrl2 = hubApp2.Urls.First();
    var hubStore2 = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<AkashicRecords.Hub.HubStore>(hubApp2.Services);
    var paired2 = await SyncSettings.PairAsync(new SyncSettings(), hubUrl2, hubStore2.CreatePairCode(10), "smoke");
    using var cache2 = new CacheClient(hubUrl2, paired2.Token, key.CacheKeys, "smoke");
    var probeName = Convert.ToHexString(SHA256.HashData("probe"u8)).ToLowerInvariant();
    await cache2.PutAsync(probeName, SlotFile.Encrypt([1, 2, 3], key.FileKey), "media\\archive\\probe.jpg");
    Check(!await cache2.IsRemovedAsync() && !SlotSpace.HubGone, "destroy: store there, not removed");
    SqliteConnection.ClearAllPools();
    Check(await SlotSpace.DestroyAsync(cache2) && !Directory.Exists(slotFolder) && !AppPaths.SlotExists(key), "destroy: hub store removed, then the whole slot folder (database included)");
    Check(await cache2.IsRemovedAsync() && Throws<HubException>(() => cache2.ListAsync().GetAwaiter().GetResult()), "destroy: the hub answers 410 to these keys from now on");

    // The other device: its copy is still on disk; at entry, the removed store takes it away, once.
    Directory.CreateDirectory(slotFolder); // the other device's copy, as it was
    new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
    using (var c = new SqliteConnectionFactory().CreateOpenConnection()) Exec(c, "CREATE TABLE probe (v TEXT); INSERT INTO probe VALUES ($v);", marker);
    Check(await SlotSpace.CheckStoreAsync(cache2) && SlotSpace.HubGone, "removed store: found at entry, this copy dropped, remembered");
    using (var c = new SqliteConnectionFactory().CreateOpenConnection())
        Check(Scalar(c, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'probe'") is 0L, "removed store: the slot starts empty");
    Check(!await SlotSpace.CheckStoreAsync(cache2), "removed store: not dropped a second time (the slot goes on, on this device only)");
    Check(await SlotSpace.DestroyAsync(null) && !Directory.Exists(slotFolder), "destroy: a slot already off the hub goes without asking it");
}
finally
{
    await hubApp2.DisposeAsync();
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(hubDir2, true); } catch (IOException) { }
}

// ---- Style copies for the computer working blind (StyleCopies), with a third throw-away hub ----
var hubDir3 = Path.Combine(Path.GetTempPath(), "akashic-storage-smoke-hub3-" + Guid.NewGuid().ToString("N"));
var hubApp3 = AkashicRecords.Hub.HubApp.Build(new[] { "--Logging:LogLevel:Default=Warning" }, new AkashicRecords.Hub.HubOptions
{
    DataDir = hubDir3, Url = "http://127.0.0.1:0", EntityTypes = ["Recipe"], ComputeHubModels = "", Downloads = false, Compute = false,
});
await hubApp3.StartAsync();
try
{
    var hubUrl3 = hubApp3.Urls.First();
    var hubStore3 = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<AkashicRecords.Hub.HubStore>(hubApp3.Services);
    async Task<string> Token3(string name) => (await SyncSettings.PairAsync(new SyncSettings(), hubUrl3, hubStore3.CreatePairCode(10), name)).Token;
    var master = RandomNumberGenerator.GetBytes(32);
    var keys3 = CacheKeys.FromMaster(master);
    using var pcSlot = new CacheClient(hubUrl3, await Token3("pc"), keys3, "pc");
    using var pcBox = new CacheClient(hubUrl3, await Token3("pc-box"), ComputeBox.Keys, "pc");
    using var phoneSlot = new CacheClient(hubUrl3, await Token3("phone"), keys3, "phone");
    using var phoneBox = new CacheClient(hubUrl3, await Token3("phone-box"), ComputeBox.Keys, "phone");

    // The PC opened on the slot: the copy (its own key), then the record (as StyleBoxCopies.CopyAsync).
    var stylePath = @"media\styles\" + Guid.NewGuid().ToString("N") + ".safetensors";
    var styleBytes = RandomNumberGenerator.GetBytes(300_000);
    var copyKey = RandomNumberGenerator.GetBytes(32);
    var styleCopy = SlotFile.Encrypt(styleBytes, copyKey);
    var boxName = ComputeBox.NewJobName();
    using (var content = new MemoryStream(styleCopy, writable: false))
        await pcBox.PutAsync(boxName, content, styleCopy.Length, CacheClient.Sha256(styleCopy), StyleCopies.BoxLabel);
    var recordName = StyleCopies.NameOf(keys3, stylePath);
    var recordBytes = StyleCopies.Seal(keys3, new StyleCopies.Record(stylePath, boxName, copyKey, styleBytes.Length));
    await pcSlot.PutAsync(recordName, recordBytes, StyleCopies.LabelPrefix);
    Check(!Contains(styleCopy, styleBytes.AsSpan(0, 64).ToArray()) && !Contains(recordBytes, Encoding.UTF8.GetBytes(boxName)),
        "style copy: neither the copy nor its record shows the file or the copy's name");

    // The phone: finds the record by the file's path, opens it with the slot's keys.
    var listedRecord = (await phoneSlot.ListAsync()).SingleOrDefault(o => StyleCopies.IsLabel(o.Label));
    var record = listedRecord is null ? null : StyleCopies.Open(keys3, listedRecord.Name, (await phoneSlot.GetAsync(listedRecord.Name))!);
    Check(listedRecord?.Name == recordName && record is not null && record.Box == boxName && record.Key.SequenceEqual(copyKey),
        "style copy: the record is found by the file's path and opened with the slot's keys");
    Check(StyleCopies.Open(CacheKeys.FromMaster(RandomNumberGenerator.GetBytes(32)), recordName, recordBytes) is null
          && StyleCopies.Open(keys3, StyleCopies.NameOf(keys3, "other"), recordBytes) is null,
        "style copy: the record does not open with other keys, nor under another name");

    // The job locked for the PC carries the copy's name and key; the PC working blind opens the copy with it.
    using var pcRsa = RSA.Create(3072);
    var request = new System.Text.Json.Nodes.JsonObject
    {
        ["kind"] = "generate", ["prompt"] = "ohwx at the beach", ["width"] = 896, ["height"] = 1152, ["tries"] = 1,
        ["styles"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            { ["box"] = record!.Box, ["key"] = Convert.ToBase64String(record.Key), ["strength"] = 0.8 }),
    };
    var jobName = ComputeBox.NewJobName();
    var (jobBytes, _) = ComputeBox.SealJob(pcRsa.ExportSubjectPublicKeyInfo(), jobName, ComputeBox.Pack(request, ReadOnlySpan<byte>.Empty));
    await phoneBox.PutAsync(jobName, jobBytes, ComputeBox.JobLabel);
    var openedJob = ComputeBox.OpenJob(pcRsa, jobName, (await pcBox.GetAsync(jobName))!);
    var given = (System.Text.Json.Nodes.JsonObject)ComputeBox.Unpack(openedJob!.Value.Plain).Json["styles"]![0]!;
    var fetched = await pcBox.GetAsync((string)given["box"]!);
    using (var plain = SlotFile.OpenRead(new MemoryStream(fetched!), Convert.FromBase64String((string)given["key"]!)))
    {
        var back = new byte[plain.Length];
        plain.ReadExactly(back);
        Check(back.SequenceEqual(styleBytes) && (double)given["strength"]! == 0.8, "style copy: the PC working blind opens the copy with the key the job carries");
    }
    Check(Throws<CryptographicException>(() => SlotFile.OpenRead(new MemoryStream(fetched!), RandomNumberGenerator.GetBytes(32)).ReadByte()),
        "style copy: without that key the copy does not open");
    Check(!Contains(fetched!, styleBytes.AsSpan(1000, 64).ToArray()), "style copy: what the box holds is encrypted");

    // The prompt as the PC rewrites it (the phone does the same before sending: data/Styles.kt rewriteWithStyles).
    var style = new AkashicRecords.Domain.ImageStyle { Name = "Élise", Trigger = "ohwx woman", Words = "soft light, film grain" };
    var cases = new[] { "élise à la plage.", "ELISE, et Élise encore", "Elisette reste là", "un portrait d'elise" };
    var rewrites = cases.Select(c => StyleMatch.Called(c, [style]).Count == 0 ? c : StyleMatch.Rewrite(c, [style])).ToArray();
    Check(rewrites[0] == "ohwx woman à la plage, soft light, film grain" && rewrites[2] == cases[2], "style prompt: name replaced by the trigger, words added, other words kept");

    // Vectors for the phone's test (StyleCopiesTest): written when asked.
    if (Environment.GetEnvironmentVariable("AKASHIC_STYLE_VECTOR") is { Length: > 0 } vectorPath)
    {
        var styleVector = new System.Text.Json.Nodes.JsonObject
        {
            ["master"] = Convert.ToHexString(master).ToLowerInvariant(),
            ["path"] = stylePath,
            ["record_name"] = recordName,
            ["record"] = Encoding.UTF8.GetString(recordBytes),
            ["box"] = boxName,
            ["key"] = Convert.ToBase64String(copyKey),
            ["style"] = new System.Text.Json.Nodes.JsonObject { ["name"] = style.Name, ["trigger"] = style.Trigger, ["words"] = style.Words },
            ["prompts"] = new System.Text.Json.Nodes.JsonArray(cases.Select(c => (System.Text.Json.Nodes.JsonNode)c!).ToArray()),
            ["rewrites"] = new System.Text.Json.Nodes.JsonArray(rewrites.Select(c => (System.Text.Json.Nodes.JsonNode)c!).ToArray()),
        };
        File.WriteAllText(vectorPath, styleVector.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"    style vectors written to {vectorPath}");
    }

    // « Détruire »: what the slot's records point to in the box (the style copy, a request's job and result, a game
    // job) is found with the slot's keys and removed; another box object stays.
    var waitJob = ComputeBox.NewJobName();
    var ladderJob = ComputeBox.NewJobName();
    var otherJob = ComputeBox.NewJobName();
    foreach (var n in new[] { waitJob, ComputeBox.ResultName(waitJob), ladderJob, otherJob }) await phoneBox.PutAsync(n, [1, 2, 3], ComputeBox.JobLabel);
    var waitId = SealedJobs.NewId();
    var waitRecord = keys3.Keyed("job\n" + waitId);
    await phoneSlot.PutAsync(waitRecord, Encoding.UTF8.GetBytes(keys3.Seal(Encoding.UTF8.GetBytes($"{{\"id\":\"{waitId}\",\"box_name\":\"{waitJob}\"}}"), "job\n" + waitRecord)), "wait/" + waitId);
    var ladderId = SealedJobs.NewId();
    var ladderRecord = keys3.Keyed("ladder\n" + ladderId);
    await phoneSlot.PutAsync(ladderRecord, Encoding.UTF8.GetBytes(keys3.Seal(Encoding.UTF8.GetBytes($"{{\"id\":\"{ladderId}\",\"box_name\":\"{ladderJob}\"}}"), "ladder\n" + ladderRecord)), "ladder/" + ladderId);
    var leftovers = await ComputeBox.LeftoversAsync(pcSlot);
    Check(leftovers.Contains(boxName) && leftovers.Contains(waitJob) && leftovers.Contains(ComputeBox.ResultName(waitJob)) && leftovers.Contains(ladderJob)
          && !leftovers.Contains(otherJob), "destroy: the slot's box objects are found through its records (style copy, request, game job, results)");
    await ComputeBox.RemoveLeftoversAsync(pcSlot, pcBox);
    Check(await pcBox.HeadAsync(boxName) is null && await pcBox.HeadAsync(waitJob) is null && await pcBox.HeadAsync(ComputeBox.ResultName(waitJob)) is null
          && await pcBox.HeadAsync(ladderJob) is null && await pcBox.HeadAsync(otherJob) is not null,
        "destroy: those box objects are removed, another device's stays");
}
finally
{
    await hubApp3.DisposeAsync();
    try { Directory.Delete(hubDir3, true); } catch (IOException) { }
}

// Clean up this program's own test data.
try { if (Directory.Exists(slotFolder)) Directory.Delete(slotFolder, true); Directory.Delete(scratch, true); File.Delete(defaultDb); } catch (IOException) { }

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

// A « À voir » row as the « Ce soir » fixture needs it (the synced values only).
sealed record WatchlistItemFx(string AddedAt, string Title, int Priority);
