using System.Net;
using AkashicRecords.Hub;
using AkashicRecords.Sync;
using AkashicRecords.Sync.SmokeTest;
using Microsoft.Data.Sqlite;

// Test of the sync engine. Each "device" is a real SQLite file with the app's Recipe table; the
// hub is the real one, in-process, on a free port, with a throw-away data folder.

if (args.Length >= 2 && args[0] == "rehearse") return await Rehearsal.RunAsync(args[1]);

// Hand tools for end-to-end checks against a hub that is already running:
//   device <db> <hubUrl> <token>   one sync of that database, as a second device would do
//   sql <db> "<statement>"         run a statement on a test database and print what it returns
//   device <db> <hubUrl> <token> <appFolder>   the same, with the files of that app folder (what the app does)
if (args.Length is 4 or 5 && args[0] == "device")
{
    using var hub = new HubClient(args[2], args[3]);
    if (args.Length == 4)
    {
        Console.WriteLine(await new SyncEngine(args[1], hub, AkashicCatalog.Tables).RunAsync());
        return 0;
    }
    FileSync.EnsureSchema(args[1]);
    var fileSync = new FileSync(args[1], args[4], hub, AkashicCatalog.FileColumns);
    var files = new FileSyncReport();
    await fileSync.PublishAsync(files);
    var rows = await new SyncEngine(args[1], hub, AkashicCatalog.AllTables).RunAsync();
    await fileSync.FetchAsync(files);
    Console.WriteLine($"{rows} ; {files}");
    return 0;
}
//   pull <db> <hubUrl> <token>     receive only (sends nothing): what a sync would bring into that database
if (args.Length == 4 && args[0] == "pull")
{
    using var hub = new HubClient(args[2], args[3]);
    Console.WriteLine(await new SyncEngine(args[1], hub, AkashicCatalog.AllTables) { PullOnly = true }.RunAsync());
    return 0;
}
//   dump <db>                      the synchronised content as it travels: rows per table, and one fingerprint
if (args.Length == 2 && args[0] == "dump")
{
    var lines = SyncEngine.WireDump(args[1], AkashicCatalog.Tables);
    foreach (var g in lines.GroupBy(l => l[..l.IndexOf('|')]).OrderBy(g => g.Key))
        Console.WriteLine($"{g.Key} {g.Count()} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", g))))[..12]}");
    return 0;
}
if (args.Length == 3 && args[0] == "sql")
{
    using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = args[1] }.ToString());
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = args[2];
    using var r = cmd.ExecuteReader();
    while (r.Read()) Console.WriteLine(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "<null>" : r.GetValue(i).ToString())));
    return 0;
}

var failures = 0;
var passed = 0;

void Check(bool ok, string what)
{
    if (ok) { passed++; Console.WriteLine($"    ok    {what}"); }
    else { failures++; Console.WriteLine($"    FAIL  {what}"); }
}

async Task Scenario(string name, Func<Lab, Task> body)
{
    Console.WriteLine($"\n[{name}]");
    await using var lab = new Lab();
    try
    {
        await lab.StartAsync();
        await body(lab);
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"    FAIL  exception: {ex.GetType().Name}: {ex.Message}");
    }
}

// ------------------------------------------------------------------------------------------

// 0. The lists of columns that hold a file's path (GUIDE-REPRISE.md §7, risk 11). The hub's clean-up keeps a file only
// while a row names it in one of HubStore.FileColumns: a column missing there and its files are removed 30 days later,
// while still in use. The PC and the hub share one list (src/AkashicRecords.Sync/FileColumns.cs), the phone keeps its own (AkashicCatalog.kt);
// here they must agree, and every column of a synchronised table in the PC's schema that looks like a file path must
// be on it (or on NotFiles, with the reason).
{
    Console.WriteLine("\n[0. Colonnes de fichiers : le hub, le PC et le telephone ont la meme liste, rien n'y manque]");
    var root = AppContext.BaseDirectory;
    while (root is not null && !File.Exists(Path.Combine(root, "AkashicRecords.sln"))) root = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
    if (root is null) { failures++; Console.WriteLine("    FAIL  racine du depot introuvable"); }
    else
    {
        static string Show(IEnumerable<(string, string)> s) => s.Any() ? string.Join(", ", s.Select(c => $"{c.Item1}.{c.Item2}")) : "rien";
        var pc = AkashicCatalog.FileColumns.Select(c => (c.Table, c.Column)).ToHashSet();
        var hub = AkashicRecords.Hub.HubStore.FileColumns.Select(c => (c.Type, c.Column)).ToHashSet();
        Check(pc.SetEquals(hub), $"hub = PC (manque au hub : {Show(pc.Except(hub))} ; en trop : {Show(hub.Except(pc))})");

        var kt = File.ReadAllText(Path.Combine(root, "android", "app", "src", "main", "java", "com", "akashicrecords", "sync", "AkashicCatalog.kt"));
        var block = System.Text.RegularExpressions.Regex.Match(kt, @"val fileColumns[^=]*=\s*listOf\((.*?)\n\s*\)", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        var phone = System.Text.RegularExpressions.Regex.Matches(block, "\"(\\w+)\"\\s+to\\s+\"(\\w+)\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToHashSet();
        Check(phone.Count > 0 && pc.SetEquals(phone), $"telephone = PC (manque au telephone : {Show(pc.Except(phone))} ; en trop : {Show(phone.Except(pc))})");

        // Every column of the PC's schema (CREATE TABLE and the ALTER TABLE … ADD COLUMN added later).
        var schema = File.ReadAllText(Path.Combine(root, "src", "AkashicRecords.Infrastructure", "Persistence", "SchemaInitializer.cs"));
        var columns = new HashSet<(string, string)>();
        foreach (System.Text.RegularExpressions.Match t in System.Text.RegularExpressions.Regex.Matches(schema, @"CREATE TABLE IF NOT EXISTS (\w+)\s*\((.*?)\n\s*\);", System.Text.RegularExpressions.RegexOptions.Singleline))
            foreach (var line in t.Groups[2].Value.Split('\n'))
                if (System.Text.RegularExpressions.Regex.Match(line.Trim(), @"^(\w+)\s+(TEXT|INTEGER|REAL|BLOB)") is { Success: true } c) columns.Add((t.Groups[1].Value, c.Groups[1].Value));
        foreach (System.Text.RegularExpressions.Match a in System.Text.RegularExpressions.Regex.Matches(schema, @"ALTER TABLE (\w+) ADD COLUMN (\w+)"))
            columns.Add((a.Groups[1].Value, a.Groups[2].Value));
        var synced = AkashicCatalog.Tables.Select(t => t.Table).ToHashSet();
        // Columns whose name looks like a file but that do not hold one of the app folder's files.
        var notFiles = new HashSet<(string, string)>
        {
            ("LadderTool", "Icon"), // the words the icon is drawn from (LadderPrompts), its picture is IconPath
        };
        var looksLikeFile = new System.Text.RegularExpressions.Regex("(Path|File|Image|Icon)$");
        var candidates = columns.Where(c => synced.Contains(c.Item1) && looksLikeFile.IsMatch(c.Item2) && !notFiles.Contains(c)).ToHashSet();
        Check(columns.Count > 100, $"schema du PC lu ({columns.Count} colonnes)");
        Check(!candidates.Except(pc).Any(), $"toute colonne de fichier d'une table synchronisee est sur la liste (manquent : {Show(candidates.Except(pc))})");
    }
}

await Scenario("1. Depart : PC et telephone ont deja les memes recettes", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    // Same content, different row ids: the phone's rows were not created in the same order.
    pc.Add("Ramen shoyu"); pc.Add("Houmous"); pc.Add("Taboule");
    phone.Add("Taboule"); phone.Add("Zzz bouche-trou"); phone.Add("Ramen shoyu"); phone.Add("Houmous");
    phone.DeleteByTitle("Zzz bouche-trou");

    var r1 = await pc.Sync();
    Check(r1.Pushed == 3 && lab.HubRows() == 3, "le PC envoie ses 3 recettes");
    var r2 = await phone.Sync();
    Check(r2.Adopted == 3 && r2.Inserted == 0 && r2.Pushed == 0, $"le telephone reconnait les 3 siennes : aucun envoi, aucun doublon [{r2}]");
    Check(phone.Count() == 3 && pc.Count() == 3 && lab.HubRows() == 3, "toujours 3 recettes partout");

    var again = new[] { await pc.Sync(), await phone.Sync(), await pc.Sync() };
    Check(again.All(r => r.NothingToDo) && lab.HubRows() == 3, "relancer la synchro ne fait plus rien");
});

await Scenario("2. Modification, ajout, suppression dans les deux sens", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Ramen shoyu", "Houmous", "Taboule");
    phone.SetCover("Houmous", "/storage/emulated/0/photo-houmous.jpg");

    pc.Edit("Houmous", notes: "plus de citron");
    await pc.Sync(); await phone.Sync();
    Check(phone.Get("Houmous")?.Notes == "plus de citron", "modif sur le PC -> arrive sur le telephone");
    Check(phone.Get("Houmous")?.Cover == "/storage/emulated/0/photo-houmous.jpg" && pc.Get("Houmous")?.Cover is null,
        "le chemin d'image du telephone reste sur le telephone (colonne locale)");

    phone.Add("Falafels", servings: 4);
    phone.Edit("Taboule", notes: "persil plat");
    await phone.Sync(); await pc.Sync();
    Check(pc.Get("Falafels")?.Servings == 4, "ajout sur le telephone -> arrive sur le PC");
    Check(pc.Get("Taboule")?.Notes == "persil plat", "modif sur le telephone -> arrive sur le PC");

    pc.DeleteByTitle("Ramen shoyu");
    await pc.Sync(); await phone.Sync();
    Check(phone.Get("Ramen shoyu") is null && phone.Count() == 3, "suppression sur le PC -> supprimee sur le telephone");
    Check(pc.Dump() == phone.Dump(), "les deux bases ont le meme contenu");
});

await Scenario("3. Conflits : dernier arrive gagne, par recette", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Ramen shoyu", "Houmous");

    pc.Edit("Houmous", notes: "version PC");
    phone.Edit("Houmous", notes: "version telephone");
    await pc.Sync();
    var r = await phone.Sync(); // the phone syncs last
    await pc.Sync();
    Check(r.Conflicts == 1, "le conflit est detecte et compte");
    Check(pc.Get("Houmous")?.Notes == "version telephone" && phone.Get("Houmous")?.Notes == "version telephone",
        "les deux gardent la version du dernier arrive (le telephone)");

    pc.DeleteByTitle("Ramen shoyu");
    phone.Edit("Ramen shoyu", notes: "editee pendant que le PC la supprimait");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.Get("Ramen shoyu")?.Notes == "editee pendant que le PC la supprimait" && phone.Count() == 2,
        "suppression contre modification : la modification arrivee en dernier gagne, la recette revient sur le PC");
    Check(pc.Dump() == phone.Dump() && (await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "contenus identiques, plus rien a echanger");
});

await Scenario("4. Coupure reseau en plein envoi", async lab =>
{
    var pc = await lab.Device("pc");
    pc.Add("Ramen shoyu"); pc.Add("Houmous");

    pc.DropNextPushAnswer(); // the hub commits, the answer never arrives
    var failed = false;
    try { await pc.Sync(); } catch (HubException) { failed = true; }
    Check(failed && lab.HubRows() == 2, "la reponse se perd alors que le hub a bien enregistre les 2 recettes");

    var retry = await pc.Sync();
    Check(lab.HubRows() == 2, "au nouvel essai, le hub n'enregistre rien en double");
    Check(retry.Conflicts == 0 && (await pc.Sync()).NothingToDo, "le PC reconnait son propre envoi et se remet d'aplomb tout seul");

    var phone = await lab.Device("phone");
    await phone.Sync();
    Check(phone.Count() == 2 && phone.Dump() == pc.Dump(), "un telephone vide recoit les 2 recettes, une fois chacune");
});

await Scenario("5. Garde-fous", async lab =>
{
    var names = Enumerable.Range(1, 10).Select(i => $"Recette {i}").ToArray();
    var (pc, phone) = await lab.SeededPair(names);

    phone.Engine.MinDeletesForBrake = 5; // the scenario uses 10 rows; the real minimum (50) is for small stores
    // The phone's table is emptied under the engine (what a botched import would look like).
    foreach (var n in names) phone.DeleteByTitle(n);
    var stopped = false;
    try { await phone.Sync(); } catch (SyncSafetyException) { stopped = true; }
    await pc.Sync();
    Check(stopped && pc.Count() == 10, "10 recettes disparues d'un coup : la synchro s'arrete, rien n'est supprime ailleurs");

    // Way out 1: « Réinitialiser la synchro » forgets those deletions; the recipes come back from the hub.
    SyncEngine.ResetForHub(phone.DbPath, Lab.Tables);
    await phone.Sync(); await pc.Sync();
    Check(phone.Count() == 10 && pc.Count() == 10 && phone.Dump() == pc.Dump(), "« Reinitialiser » : les recettes reviennent du serveur, plus de blocage");

    // Way out 2: they were deleted on purpose: « C'était voulu : envoyer ces suppressions », once.
    foreach (var n in names) phone.DeleteByTitle(n);
    var brake = 0;
    try { await phone.Sync(); } catch (SyncSafetyException ex) { brake = ex.BrakeDeletes; }
    phone.Engine.AllowMassDelete = true;
    var wanted = await phone.Sync();
    phone.Engine.AllowMassDelete = false;
    await pc.Sync();
    Check(brake == 10 && wanted.PushedDeletes == 10 && pc.Count() == 0, $"« C'etait voulu » : le compte est donne ({brake}) et les suppressions partent [{wanted}]");

    // Deleting a couple of recipes on purpose still works.
    var (pc2, phone2) = await lab.SeededPair(names.Select(n => "B " + n).ToArray());
    phone2.DeleteByTitle("B Recette 1"); phone2.DeleteByTitle("B Recette 2");
    await phone2.Sync(); await pc2.Sync();
    Check(pc2.Get("B Recette 1") is null && pc2.Get("B Recette 3") is not null, "2 suppressions voulues passent normalement");

    // Emptying one table while the rest of the base is there (the shopping list cleared): an ordinary use, it goes
    // through, and the other changes of that sync with it.
    var (pc3, phone3) = await lab.SeededPair(names.Select(n => "C " + n).ToArray());
    foreach (var d in new[] { "2026-11-01", "2026-11-02", "2026-11-03", "2026-11-04", "2026-11-05", "2026-11-06", "2026-11-07", "2026-11-08", "2026-11-09", "2026-11-10", "2026-11-11", "2026-11-12" })
        pc3.WriteDay(d, "journee " + d);
    await pc3.Sync(); await phone3.Sync();
    foreach (var n in names) phone3.DeleteByTitle("C " + n);
    phone3.Add("C Nouvelle recette");
    var cleared = await phone3.Sync(); await pc3.Sync();
    Check(cleared.PushedDeletes == 10 && !pc3.Titles().Any(t => t.StartsWith("C Recette")) && pc3.Get("C Nouvelle recette") is not null,
        $"une table videe en entier (le reste de la base present) passe, avec les autres changements [{cleared}]");

    // A device that already synced, paired with another (empty) hub: that hub's journal is not the one this database
    // last synchronised with (HubStore.Journal.cs), so the device starts over with it on its own, as pairing with a
    // new server always meant: everything here goes to it. (Only a hub that knows this device's token gets that far.)
    await using var other = new Lab();
    await other.StartAsync();
    var lost = await other.Device("pc-egare", existingDb: pc2.DbPath);
    var first = await lost.Sync();
    Check(first.HubRestored && other.HubRows() > 0, $"base deja synchronisee appairee a un autre hub : elle repart avec lui d'elle-meme [{first}]");

    // « Réinitialiser la synchro » by hand still works the same: everything here goes again, and the other devices
    // that join get those rows, without a copy of what they already have.
    SyncEngine.ResetForHub(lost.DbPath);
    await lost.Sync();
    var joined = await other.Device("tel-rejoint");
    await joined.Sync();
    var again = await lost.Sync();
    Check(other.HubRows() > 0 && joined.Count() == pc2.Count() && lost.Count() == pc2.Count() && again.Pushed == 0,
        $"apres reinitialisation : tout part vers le nouveau hub, un autre appareil le recoit, sans doublon [{again}]");
});

await Scenario("6. Versions differentes de l'app", async lab =>
{
    var pc = await lab.Device("pc");
    var old = await lab.Device("vieux-telephone", withoutServings: true); // a build from before the Servings column
    pc.Add("Falafels", servings: 4);
    await pc.Sync(); await old.Sync();
    Check(old.Get("Falafels") is not null, "un appareil sans la colonne 'Servings' recoit quand meme la recette");

    old.Edit("Falafels", notes: "au four");
    await old.Sync(); await pc.Sync();
    var got = pc.Get("Falafels");
    Check(got?.Notes == "au four" && got.Servings == 4, "sa modification arrive sur le PC sans effacer le champ qu'il ne connait pas");
});

await Scenario("8. Fusion champ par champ", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Houmous", "Falafels", "Taboule");

    // Different fields of the same recipe, each device offline.
    pc.Set("Houmous", "Ingredients", "pois chiches, tahin, CITRON");
    phone.Set("Houmous", "Notes", "servir tiede");
    await pc.Sync();
    var r = await phone.Sync();
    await pc.Sync();
    Check(pc.Field("Houmous", "Ingredients") == "pois chiches, tahin, CITRON" && pc.Field("Houmous", "Notes") == "servir tiede"
          && phone.Field("Houmous", "Ingredients") == "pois chiches, tahin, CITRON" && phone.Field("Houmous", "Notes") == "servir tiede",
        "ingredients modifies sur le PC, notes sur le telephone : les deux modifications sont gardees partout");
    Check(r.Conflicts == 1 && r.SetAside == 0 && phone.SetAside().Count == 0 && pc.SetAside().Count == 0,
        "aucune version mise de cote : rien n'etait en concurrence");

    // The same field on both sides.
    pc.Set("Falafels", "Notes", "version PC");
    phone.Set("Falafels", "Notes", "version telephone");
    phone.Set("Falafels", "Tags", "street food");
    await pc.Sync();
    r = await phone.Sync();
    await pc.Sync();
    Check(pc.Field("Falafels", "Notes") == "version telephone" && phone.Field("Falafels", "Notes") == "version telephone"
          && pc.Field("Falafels", "Tags") == "street food",
        "meme champ modifie des deux cotes : le dernier a synchroniser garde le sien, le reste est fusionne");
    var aside = phone.SetAside();
    Check(r.SetAside == 1 && aside.Count == 1 && aside[0] is { Field: "Notes", LostValue: "version PC", KeptValue: "version telephone", Label: "Falafels" }
          && aside[0].LostDevice.StartsWith("pc-"),
        "la version ecartee (celle du PC) est conservee sur le telephone, avec la recette, le champ et l'appareil d'origine");
    SyncEngine.DismissConflict(phone.DbPath, aside[0].Id);
    Check(phone.SetAside().Count == 0, "une fois lue, elle peut etre effacee");

    // Edit against delete, both ways: the edit wins.
    pc.DeleteByTitle("Taboule");
    phone.Set("Taboule", "Notes", "persil plat");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    phone.DeleteByTitle("Houmous");
    pc.Set("Houmous", "Notes", "avec du cumin");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.Field("Taboule", "Notes") == "persil plat" && phone.Field("Houmous", "Notes") == "avec du cumin" && pc.Count() == 3 && phone.Count() == 3,
        "modification contre suppression, dans les deux sens : la modification gagne, la recette revient");
    Check(pc.Dump() == phone.Dump() && (await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "contenus identiques, plus rien a echanger");
});

await Scenario("9. Journal : la meme journee ecrite sur deux appareils", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");

    // The PC wrote the day; the phone only opened it (an empty entry, created at another time).
    pc.WriteDay("2026-11-25", "Mini-PC installe, synchro en route.", "Mercredi");
    phone.WriteDay("2026-11-25", "", time: "T21:14:03.1234567");
    pc.WriteDay("2026-11-24", "Journee calme.");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(phone.Day("2026-11-25").SequenceEqual(new[] { "Mini-PC installe, synchro en route." }) && pc.Day("2026-11-25").Count == 1,
        "une entree vide d'un cote, ecrite de l'autre : une seule entree pour ce jour, avec le texte");
    Check(phone.SetAside().Count == 0 && phone.Day("2026-11-24").Count == 1, "rien n'est mis de cote, et l'autre journee arrive normalement");

    // Both wrote that same day, differently, before ever syncing.
    pc.WriteDay("2026-11-26", "Texte ecrit sur le PC.");
    phone.WriteDay("2026-11-26", "Texte ecrit sur le telephone.", time: "T08:30:00.0000000");
    await pc.Sync();
    var r = await phone.Sync();
    await pc.Sync();
    Check(pc.Day("2026-11-26").Count == 1 && phone.Day("2026-11-26").Count == 1 && pc.Day("2026-11-26")[0] == phone.Day("2026-11-26")[0],
        "deux textes differents pour le meme jour : toujours une seule entree, identique des deux cotes");
    Check(r.SetAside >= 1 && phone.SetAside().Any(c => c.Field == "Text" && c.LostValue == "Texte ecrit sur le PC."),
        "le texte qui n'a pas ete retenu est mis de cote, pas perdu");

    // From then on it is one entry: ordinary edits flow.
    pc.RewriteDay("2026-11-24", "Journee calme. Promenade le soir.");
    await pc.Sync(); await phone.Sync();
    Check(phone.Day("2026-11-24")[0] == "Journee calme. Promenade le soir.", "ensuite, une modification du journal circule comme pour une recette");
});

await Scenario("11. Premier rapprochement de deux appareils qui n'ont pas tout a fait les memes donnees", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    // The phone still has last week's copy of one recipe; the PC has edited it since.
    pc.Add("Gaspacho"); phone.Add("Gaspacho");
    pc.Add("Houmous"); phone.Add("Houmous");
    pc.Set("Gaspacho", "Instructions", "1. Mixer. 2. Servir frais. 3. Ajouter des croutons.");
    pc.Set("Gaspacho", "Notes", "meilleur le lendemain");
    await pc.Sync();
    var r = await phone.Sync();
    await pc.Sync();
    Check(pc.Count() == 2 && phone.Count() == 2, "meme titre des deux cotes : une seule recette, pas de doublon");
    Check(phone.Field("Gaspacho", "Instructions") == "1. Mixer. 2. Servir frais. 3. Ajouter des croutons." && phone.Field("Gaspacho", "Notes") == "meilleur le lendemain"
          && pc.Field("Gaspacho", "Instructions") == "1. Mixer. 2. Servir frais. 3. Ajouter des croutons.",
        "la version la plus complete est gardee partout, quel que soit l'appareil qui synchronise en dernier");
    Check(r.SetAside == 1 && phone.SetAside().Single() is { Field: "Instructions", LostValue: "etapes" },
        "l'ancienne version du champ est mise de cote sur le telephone, pas jetee");
    Check(pc.Dump() == phone.Dump() && (await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "contenus identiques, plus rien a echanger");
});

await Scenario("12. Fichiers : photos, couvertures", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var cover = new byte[40_000]; new Random(1).NextBytes(cover);
    var shot = new byte[25_000]; new Random(2).NextBytes(shot);

    pc.AddPhoto(@"media\covers\aaa111.jpg", cover, "couverture");
    await pc.Sync();
    await phone.Sync();
    Check(pc.LastFiles.Uploaded == 1 && phone.LastFiles.Downloaded == 1 && phone.FileBytes("media/covers/aaa111.jpg")?.SequenceEqual(cover) == true,
        "une image ajoutee sur le PC arrive sur le telephone, identique au bit pres");

    phone.AddPhoto("references/bbb222.jpg", shot, "capture");
    await phone.Sync();
    await pc.Sync();
    Check(pc.FileBytes(@"references\bbb222.jpg")?.SequenceEqual(shot) == true && pc.PhotoRows() == 2 && phone.PhotoRows() == 2,
        "une image ajoutee sur le telephone arrive sur le PC (chemin a barres obliques compris)");

    await pc.Sync(); await phone.Sync();
    Check(pc.LastFiles is { Uploaded: 0, Downloaded: 0 } && phone.LastFiles is { Uploaded: 0, Downloaded: 0 }, "ensuite, aucun fichier n'est renvoye ni retelecharge");

    // The same picture under two names: its content is stored once on the hub.
    pc.AddPhoto(@"media\covers\ccc333.jpg", cover, "meme image, autre nom");
    await pc.Sync(); await phone.Sync();
    Check(pc.LastFiles.Uploaded == 0 && phone.FileBytes("media/covers/ccc333.jpg")?.SequenceEqual(cover) == true,
        "meme contenu sous un autre nom : rien n'est renvoye au hub, le telephone le recoit quand meme");

    // A row pointing at a file that does not exist here (a photo deleted by hand): no crash, nothing invented.
    pc.AddPhotoRow(@"media\photos\absente.jpg", "fichier manquant");
    await pc.Sync(); await phone.Sync();
    Check(phone.PhotoRows() == 4 && phone.FileBytes("media/photos/absente.jpg") is null, "une ligne dont le fichier manque circule quand meme, sans fichier");

    // A path that tries to leave the app folder is never read nor written.
    phone.AddPhotoRow(@"..\..\ailleurs.txt", "chemin douteux");
    phone.AddPhotoRow(@"C:\Windows\win.ini", "chemin absolu");
    await phone.Sync(); await pc.Sync();
    Check(FileSync.Normalize(@"..\..\ailleurs.txt") is null && FileSync.Normalize(@"C:\Windows\win.ini") is null && FileSync.Normalize(@"media\..\..\x") is null
          && FileSync.Normalize(@"media\covers\x.jpg") == "media/covers/x.jpg",
        "un chemin qui sort du dossier de l'app est ignore");
});

await Scenario("13. Musique : le catalogue partout, les fichiers au choix de chaque appareil", async lab =>
{
    var pc = await lab.Device("pc");                           // keeps every track
    var phone = await lab.Device("phone", chosenMusic: true);  // keeps only what it is told to
    byte[] Audio(int seed) { var b = new byte[60_000]; new Random(seed).NextBytes(b); return b; }

    pc.AddPhoto(@"music\Celeste\01 Prologue.mp3", Audio(1), "Prologue");
    pc.AddPhoto(@"music\Celeste\02 First Steps.mp3", Audio(2), "First Steps");
    pc.AddPhoto(@"music\Vivaldi\Ete.mp3", Audio(3), "Ete");
    await pc.Sync(); await phone.Sync();
    Check(phone.PhotoRows() == 3 && phone.LastFiles.Downloaded == 0 && phone.FileBytes("music/Celeste/01 Prologue.mp3") is null,
        "le telephone voit les 3 pistes du catalogue mais ne telecharge aucun fichier de lui-meme");

    phone.Keep(@"music\Vivaldi\Ete.mp3", true);
    await phone.Sync();
    Check(phone.LastFiles.Downloaded == 1 && phone.FileBytes("music/Vivaldi/Ete.mp3")?.SequenceEqual(Audio(3)) == true
          && phone.FileBytes("music/Celeste/02 First Steps.mp3") is null,
        "une piste marquee 'a garder' est telechargee, et elle seule");

    // A track added on the phone goes up, and the PC (which keeps everything) fetches it.
    phone.AddPhoto("music/Telephone/Enregistrement.mp3", Audio(4), "Enregistrement");
    await phone.Sync(); await pc.Sync();
    Check(pc.FileBytes(@"music\Telephone\Enregistrement.mp3")?.SequenceEqual(Audio(4)) == true, "une piste ajoutee sur le telephone arrive sur le PC");

    // Removing a file by hand takes the track off THIS device only.
    pc.RemoveFileByHand(@"music\Celeste\01 Prologue.mp3");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.FileBytes(@"music\Celeste\01 Prologue.mp3") is null && pc.PhotoRows() == 4 && phone.PhotoRows() == 4,
        "un fichier retire a la main du PC n'est pas retelecharge, et la piste reste au catalogue partout");
    phone.Keep(@"music\Celeste\01 Prologue.mp3", true);
    await phone.Sync();
    Check(phone.FileBytes("music/Celeste/01 Prologue.mp3")?.SequenceEqual(Audio(1)) == true, "le telephone peut toujours la recuperer : le serveur l'a gardee");
    pc.Keep(@"music\Celeste\01 Prologue.mp3", true);
    await pc.Sync();
    Check(pc.FileBytes(@"music\Celeste\01 Prologue.mp3")?.SequenceEqual(Audio(1)) == true, "et le PC aussi, s'il la redemande");

    // A large library goes up in slices: each run stops at its time budget and resumes.
    var slow = await lab.Device("pc-lent", budgetMs: 0);
    for (var i = 0; i < 6; i++) slow.AddPhoto($@"music\Lot\piste{i}.mp3", Audio(10 + i), $"piste {i}");
    await slow.Sync();
    var firstRun = slow.LastFiles;
    var runs = 1;
    while (slow.LastFiles.ToSend > 0 && runs < 20) { await slow.Sync(); runs++; }
    await phone.Sync();
    Check(firstRun.Uploaded < 6 && firstRun.ToSend > 0 && runs > 1 && slow.LastFiles.ToSend == 0 && phone.PhotoRows() == 10,
        $"une grosse bibliotheque part par tranches ({runs} passages ici), sans rien perdre");
});

await Scenario("10. Mise a niveau depuis la premiere version du moteur", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Houmous", "Falafels");
    pc.ForgetAncestors(); phone.ForgetAncestors(); // as written by the first engine: a hash, no ancestor

    Check((await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "premier passage du nouveau moteur : rien n'est renvoye");
    pc.Set("Houmous", "Ingredients", "pois chiches, tahin, citron vert");
    phone.Set("Houmous", "Notes", "servir tiede");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.Field("Houmous", "Notes") == "servir tiede" && phone.Field("Houmous", "Ingredients") == "pois chiches, tahin, citron vert"
          && phone.SetAside().Count == 0 && pc.Dump() == phone.Dump(),
        "les recettes deja synchronisees profitent de la fusion champ par champ");
});

await Scenario("14. Un appareil qui avait saute une table renvoie les memes lignes sous d'autres identifiants", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    pc.Add("Houmous"); pc.Add("Taboule");
    await pc.Sync();
    // The phone holds the same rows, but its cursor went past the PC's ones while it ignored the table.
    phone.Add("Houmous"); phone.Add("Taboule");
    await phone.Sync(); // (the twins are recognised: undo that by hand, as the old app version did)
    phone.ForgetLinks();
    phone.SkipTo(lab.HubRows());
    var dup = await phone.Sync();
    Check(dup.Pushed == 2 && lab.HubRows() == 4, $"le telephone renvoie ses 2 recettes comme nouvelles : le hub a des doublons [{dup}]");
    var r = await pc.Sync();
    Check(pc.Count() == 2 && r.Adopted == 2, $"le PC les reconnait au lieu de les ajouter ou de bloquer [{r}]");
    pc.Edit("Houmous", "plus de cumin"); await pc.Sync(); await phone.Sync();
    Check(phone.Field("Houmous", "Notes") == "plus de cumin", "une modif sur le PC arrive sur le telephone");
    phone.Edit("Taboule", "persil plat"); await phone.Sync(); await pc.Sync();
    Check(pc.Field("Taboule", "Notes") == "persil plat" && pc.Count() == 2 && phone.Count() == 2, "une modif sur le telephone arrive sur le PC, toujours 2 recettes de chaque cote");
    phone.DeleteByTitle("Taboule"); await phone.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Get("Taboule") is null && phone.Get("Taboule") is null, "une suppression sur le telephone supprime aussi sur le PC");
    Check(pc.Dump() == phone.Dump() && (await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "contenus identiques, plus rien a echanger");
});

// 14b. The other way round: the device that keeps the second entity as an alias deletes the row. Both entities must go,
// or the row stays on the device that knows it under the second one (and comes back on a new device).
await Scenario("14b. Une ligne connue du hub sous deux identifiants : la supprimer les supprime tous les deux", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    pc.Add("Houmous"); pc.Add("Taboule"); pc.Add("Falafels");
    await pc.Sync();
    phone.Add("Houmous"); phone.Add("Taboule"); phone.Add("Falafels");
    await phone.Sync();
    phone.ForgetLinks();
    phone.SkipTo(lab.HubRows());
    await phone.Sync(); await pc.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM sync_map WHERE alias = 1 AND deleted = 0") == 3, "le PC connait chaque recette sous deux identifiants");

    pc.DeleteByTitle("Taboule");
    var r = await pc.Sync();
    await phone.Sync();
    Check(r.PushedDeletes == 2 && phone.Get("Taboule") is null, $"supprimee sur le PC, elle part aussi du telephone [{r}]");

    // What an older version left behind: the row and its own entity gone, the alias still alive.
    pc.Sql("DELETE FROM Recipe WHERE Title = 'Falafels'");
    pc.Sql("UPDATE sync_map SET deleted = 1, local_id = NULL WHERE alias = 0 AND deleted = 0 AND local_id NOT IN (SELECT Id FROM Recipe)");
    await pc.Sync(); await phone.Sync();
    Check(phone.Get("Falafels") is null, "une suppression restee a moitie faite par une ancienne version se termine");

    // Deleted on the PC, edited on the phone meanwhile: the edit still wins, under one identity.
    phone.Edit("Houmous", "plus de cumin"); await phone.Sync();
    pc.DeleteByTitle("Houmous"); await pc.Sync(); await phone.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Field("Houmous", "Notes") == phone.Field("Houmous", "Notes") && pc.Dump() == phone.Dump(), "supprimee ici, modifiee la-bas : les deux appareils disent la meme chose");
    Check((await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "plus rien a echanger");
    var fresh = await lab.Device("neuf");
    await fresh.Sync();
    Check(fresh.Dump() == pc.Dump(), "un appareil neuf recoit la meme liste, rien de supprime ne revient");
});

await Scenario("15. Un type ajoute au catalogue apres coup : ses lignes deja sur le hub arrivent", async lab =>
{
    // Three devices on a version of the app that does not synchronise the journal yet (as the PC with QuickNote on 30 Nov).
    var withoutJournal = Lab.Tables.Where(t => t.EntityType != "JournalEntry").ToList();
    var pc = await lab.Device("pc");            // its database was last synchronised by an engine older than this fix
    var laptop = await lab.Device("laptop");    // already on this engine
    var slot = await lab.Device("slot");        // through a store that cannot list the hub's state (journal again)
    foreach (var d in new[] { pc, laptop, slot }) { d.UseCatalogue(withoutJournal, journalOnly: d == slot); d.Add("Houmous " + d.Name); await d.Sync(); }

    var phone = await lab.Device("phone");      // the newer version: it writes journal entries
    phone.WriteDay("2026-11-28", "premiere note"); phone.WriteDay("2026-11-29", "deuxieme note"); phone.WriteDay("2026-11-30", "troisieme note");
    phone.WriteDay("2026-11-27", "note effacee");
    await phone.Sync();
    phone.RewriteDay("2026-11-30", "troisieme note, corrigee");
    phone.DeleteDay("2026-11-27");
    phone.Add("Taboule");
    await phone.Sync();

    foreach (var d in new[] { pc, laptop, slot }) await d.Sync();
    Check(pc.DayCount() == 0 && pc.Get("Taboule") is not null && laptop.DayCount() == 0 && slot.DayCount() == 0,
        "l'ancienne version passe devant les notes sans les prendre (le curseur avance quand meme)");

    pc.ForgetCaughtUp();
    var hubRows = lab.HubRows();
    foreach (var d in new[] { pc, laptop, slot })
    {
        d.UseCatalogue(Lab.Tables, journalOnly: d == slot);
        var r = await d.Sync();
        Check(d.DayCount() == 3 && d.Day("2026-11-30").SequenceEqual(["troisieme note, corrigee"]) && d.Day("2026-11-27").Count == 0
              && (r.Inserted == 3 || d == slot) && r.Pushed == 0, // (the journal replays history: the deleted note comes and goes)
            $"{d.Name} : apres la mise a jour, les 3 notes existantes arrivent (derniere version, pas l'effacee), rien n'est renvoye [{r}]");
    }
    Check(lab.HubRows() == hubRows && (await phone.Sync()).NothingToDo, "aucun doublon envoye au hub");
    Check((await pc.Sync()).NothingToDo && (await laptop.Sync()).NothingToDo && (await slot.Sync()).Pulled == 0,
        "la synchro suivante ne refait pas le rattrapage");

    pc.RewriteDay("2026-11-29", "deuxieme note, vue sur le PC"); await pc.Sync(); await phone.Sync();
    Check(phone.Day("2026-11-29").SequenceEqual(["deuxieme note, vue sur le PC"]) && phone.DayCount() == 3,
        "les notes rattrapees sont bien reliees : une modif sur le PC arrive sur le telephone, sans doublon");
});

await Scenario("16. Un parent supprime d'un cote, un enfant modifie de l'autre (cle etrangere du PC)", async lab =>
{
    // The PC's schema enforces the link (REFERENCES ... ON DELETE CASCADE); the phone's does not.
    var tables = Lab.Tables.Concat(new SyncTable[]
    {
        new("PersonalProject", "PersonalProject") { MatchColumns = ["CreatedAt"] },
        new("ProjectTask", "ProjectTask")
        {
            Refs = new Dictionary<string, string> { ["ProjectId"] = "PersonalProject" }, RequiredRefs = ["ProjectId"],
            MatchColumns = ["ProjectId", "Text"],
        },
    }).ToList();
    const string project = "CREATE TABLE PersonalProject (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL);";
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    pc.Sql(project + "CREATE TABLE ProjectTask (Id INTEGER PRIMARY KEY AUTOINCREMENT, ProjectId INTEGER NOT NULL REFERENCES PersonalProject(Id) ON DELETE CASCADE, Text TEXT NOT NULL, IsDone INTEGER NOT NULL DEFAULT 0);");
    phone.Sql(project + "CREATE TABLE ProjectTask (Id INTEGER PRIMARY KEY AUTOINCREMENT, ProjectId INTEGER NOT NULL, Text TEXT NOT NULL, IsDone INTEGER NOT NULL DEFAULT 0);");
    pc.UseCatalogue(tables); phone.UseCatalogue(tables);

    pc.Sql("INSERT INTO PersonalProject (Title, CreatedAt) VALUES ('Demenagement', '2026-12-01T10:00:00');" +
           "INSERT INTO ProjectTask (ProjectId, Text) VALUES (1, 'cartons'), (1, 'adresse');");
    await pc.Sync(); await phone.Sync();
    Check(phone.Long("SELECT COUNT(*) FROM ProjectTask") == 2, "le projet et ses 2 taches arrivent sur le telephone");

    // The PC deletes the project (its tasks go with it); meanwhile the phone edits one of them.
    pc.Sql("DELETE FROM PersonalProject");
    Check(pc.Long("SELECT COUNT(*) FROM ProjectTask") == 0, "(le PC applique sa cle etrangere : les taches partent avec le projet)");
    phone.Sql("UPDATE ProjectTask SET Text = 'cartons (20)' WHERE Text = 'cartons'");
    await pc.Sync();
    await phone.Sync();
    string? stuck = null;
    try { await pc.Sync(); } catch (Exception ex) { stuck = ex.Message; }
    Check(stuck is null, $"la synchro du PC n'est pas bloquee ({stuck ?? "ok"})");
    Check(phone.Long("SELECT COUNT(*) FROM ProjectTask") == 0 && pc.Long("SELECT COUNT(*) FROM ProjectTask") == 0
          && phone.Long("SELECT COUNT(*) FROM PersonalProject") == 0,
        "la tache dont le projet a disparu est supprimee partout (pas de lien a 0)");
    Check((await phone.Sync()).NothingToDo && (await pc.Sync()).NothingToDo, "plus rien a echanger");

    // An older phone sends such a task with its link at 0, as it used to: the PC takes it as deleted and goes on.
    Mutation Row(string type, Dictionary<string, object?> row) =>
        new(Guid.NewGuid().ToString(), type, Guid.NewGuid().ToString(), 0, System.Text.Json.JsonSerializer.SerializeToElement(row), false);
    lab.PushAsHub([
        Row("ProjectTask", new() { ["ProjectId"] = 0, ["Text"] = "orpheline", ["IsDone"] = 0 }),
        Row("Recipe", new() { ["Title"] = "Apres l'orpheline", ["Category"] = "", ["Ingredients"] = "", ["Instructions"] = "", ["Notes"] = "", ["Tags"] = "", ["CreatedAt"] = "2026-12-02T08:00:00" }),
    ]);
    stuck = null;
    try { await pc.Sync(); } catch (Exception ex) { stuck = ex.Message; }
    Check(stuck is null && pc.Long("SELECT COUNT(*) FROM ProjectTask") == 0 && pc.Get("Apres l'orpheline") is not null,
        $"une tache recue avec un lien a 0 n'est pas inseree, la suite arrive ({stuck ?? "ok"})");

    // Any other row the PC cannot store (here a uniqueness the hub does not know) is set aside, the rest goes on.
    pc.Sql("CREATE UNIQUE INDEX project_title ON PersonalProject(Title)");
    lab.PushAsHub([
        Row("PersonalProject", new() { ["Title"] = "Jardin", ["CreatedAt"] = "2026-12-02T09:00:00" }),
        Row("PersonalProject", new() { ["Title"] = "Jardin", ["CreatedAt"] = "2026-12-02T09:30:00" }),
        Row("Recipe", new() { ["Title"] = "Apres le doublon", ["Category"] = "", ["Ingredients"] = "", ["Instructions"] = "", ["Notes"] = "", ["Tags"] = "", ["CreatedAt"] = "2026-12-02T10:00:00" }),
    ]);
    SyncReport? r = null;
    stuck = null;
    try { r = await pc.Sync(); } catch (Exception ex) { stuck = ex.Message; }
    Check(stuck is null && r?.Failed == 1 && pc.Get("Apres le doublon") is not null && pc.Long("SELECT COUNT(*) FROM sync_failed") == 1,
        $"une ligne refusee par la base du PC est notee a part, les autres arrivent ({stuck ?? r?.ToString()})");
    pc.Sql("DROP INDEX project_title");
    await pc.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM PersonalProject WHERE Title = 'Jardin'") == 2 && pc.Long("SELECT COUNT(*) FROM sync_failed") == 0,
        "elle est reprise a la synchro suivante, une fois l'obstacle leve");
});

await Scenario("17. Fusion : dates de creation sans conflit, champs lies qui changent ensemble", async lab =>
{
    // Ingredients + Instructions stand for a poem's Text + RichContent: one value for the merge.
    var tables = Lab.Tables.Select(t => t.EntityType == "Recipe" ? t with { FieldGroups = [["Ingredients", "Instructions"]] } : t).ToList();
    var (pc, phone) = await lab.SeededPair("Houmous", "Taboule");
    pc.UseCatalogue(tables); phone.UseCatalogue(tables);

    pc.Set("Houmous", "CreatedAt", "2026-11-20T09:00:00.0000000+01:00");
    phone.Set("Houmous", "CreatedAt", "2026-11-22T09:00:00");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.Field("Houmous", "CreatedAt") == "2026-11-20T09:00:00.0000000+01:00" && phone.Field("Houmous", "CreatedAt") == pc.Field("Houmous", "CreatedAt")
          && phone.SetAside().Count == 0 && pc.SetAside().Count == 0,
        "deux dates de creation differentes : la plus ancienne partout, sans carte de conflit");

    pc.Set("Taboule", "Ingredients", "boulgour, persil (PC)");
    phone.Set("Taboule", "Instructions", "hacher fin (telephone)");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    var mixed = pc.Field("Taboule", "Ingredients") == "boulgour, persil (PC)" && pc.Field("Taboule", "Instructions") == "hacher fin (telephone)";
    Check(!mixed && pc.Field("Taboule", "Instructions") == "hacher fin (telephone)" && pc.Field("Taboule", "Ingredients") == phone.Field("Taboule", "Ingredients")
          && phone.SetAside().Count(c => c.Field == "Ingredients" && SyncNotices.Shown(c.LostValue) == "boulgour, persil (PC)") == 1,
        "deux champs lies modifies chacun d'un cote : une seule version gagne les deux, l'autre est mise de cote");
});

await Scenario("18. Liens d'agenda : identifiants traduits, et reparation de ceux qu'une ancienne version a stockes", async lab =>
{
    var tables = Lab.Tables.Append(new SyncTable("Link", "Link")
    {
        KindRefs = [new KindRef("PrimaryId", "Kind", new Dictionary<string, string> { ["Recipe"] = "Recipe" })],
        MatchColumns = ["Kind", "PrimaryId"],
    }).ToList();
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    foreach (var d in new[] { pc, phone }) { d.Sql("CREATE TABLE Link (Id INTEGER PRIMARY KEY AUTOINCREMENT, Kind TEXT NOT NULL, PrimaryId INTEGER NOT NULL)"); d.UseCatalogue(tables); }
    phone.Add("Bouche-trou"); phone.Add("Autre"); await phone.Sync(); // the phone's row ids differ from the PC's
    pc.Add("Houmous");
    pc.Sql("INSERT INTO Link (Kind, PrimaryId) VALUES ('Recipe', (SELECT Id FROM Recipe WHERE Title = 'Houmous'))");
    await pc.Sync(); await phone.Sync();
    var houmous = phone.Long("SELECT Id FROM Recipe WHERE Title = 'Houmous'");
    Check(phone.Long("SELECT PrimaryId FROM Link") == houmous, "le lien pointe sur la recette du telephone (identifiant traduit)");

    // What an older version stored: the sync id itself, as text.
    var syncId = phone.Field("Houmous", "(SELECT sync_id FROM sync_map WHERE entity_type = 'Recipe' AND local_id = Recipe.Id)");
    phone.Sql($"UPDATE Link SET PrimaryId = '{syncId}'");
    var r = await phone.Sync();
    Check(phone.Long("SELECT PrimaryId FROM Link") == houmous && phone.Long("SELECT typeof(PrimaryId) = 'integer' FROM Link") == 1,
        $"un lien stocke en texte par une ancienne version est repare [{r}]");
});

await Scenario("19. Fichiers : le meme chemin ecrit avec une autre casse n'est liste qu'une fois", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var content = new byte[] { 1, 2, 3, 4, 5 };
    phone.AddPhoto("media/photo/vacances.jpg", content, "Vacances");
    await phone.Sync(); await pc.Sync();
    // The PC holds the same file under its own spelling, and a row naming it that way.
    pc.AddPhoto(@"media\Photo\Vacances.jpg", content, "Vacances PC");
    await pc.Sync(); await phone.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM sync_file") == 1 && phone.Long("SELECT COUNT(*) FROM sync_file") == 1,
        "une seule entree d'index pour les deux ecritures du chemin");
});

await Scenario("19b. Fichiers listes mais absents du hub : ni « a recevoir » ni redemandes, renvoyes par qui les a", async lab =>
{
    static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();
    byte[] a = [1, 1, 1], b = [2, 2, 2], ghost = [3, 3, 3, 3];
    var pc = await lab.Device("pc");
    pc.AddPhoto("media/photo/a.jpg", a, "A");
    pc.AddPhoto("media/photo/b.jpg", b, "B");
    // A row listed by a device that never sent its content.
    pc.AddPhotoRow("media/photo/fantome.jpg", "Fantome");
    pc.Sql($"INSERT INTO sync_file(Path, Hash, Size) VALUES ('media/photo/fantome.jpg', '{Sha(ghost)}', 4)");
    await pc.Sync();
    lab.LoseBlob(Sha(b)); // and one the server lost

    var phone = await lab.Device("phone");
    await phone.Sync();
    Check(phone.LastFiles is { Downloaded: 1, MissingOnHub: 2, ToFetch: 0, Missing: 0 } && phone.FileBytes("media/photo/a.jpg") is not null,
        $"le telephone recoit ce que le hub a ; 2 fichiers manquent sur le serveur, rien « a recevoir » [{phone.LastFiles}]");
    Check(phone.LastFiles.MissingLine == "2 fichiers manquent sur le serveur : ils reviendront si un autre appareil les a encore.", "les reglages le disent simplement");

    await phone.Sync();
    Check(phone.LastFiles is { Missing: 0, MissingOnHub: 2, ToFetch: 0 }, "pas redemandes a la synchro suivante (le hub a dit qu'il ne les a pas)");
    Check(FileSync.MissingOnHubCount(phone.DbPath) == 2, "le compte se relit entre deux lancements");

    // The PC, which has b, checks once a day what the hub still holds, and sends it again.
    await pc.Sync();
    Check(pc.LastFiles.Resent == 0 && !lab.HubHas(Sha(b)), "le PC ne verifie qu'une fois par jour");
    pc.FilesClock = DateTime.UtcNow.AddHours(25);
    await pc.Sync();
    Check(pc.LastFiles is { Resent: 1, Uploaded: 1 } && lab.HubHas(Sha(b)), $"le lendemain, le PC renvoie le fichier perdu par le serveur [{pc.LastFiles}]");
    await phone.Sync();
    Check(phone.FileBytes("media/photo/b.jpg") is { } got && got.SequenceEqual(b) && phone.LastFiles.MissingOnHub == 1,
        $"le telephone le recoit des qu'il est revenu ; il n'en manque plus qu'un [{phone.LastFiles}]");

    // A hub too old to say what it lacks: each missing file asked for once a day only.
    var tablet = await lab.Device("tablette");
    tablet.OldHub = true;
    await tablet.Sync();
    Check(tablet.LastFiles is { Missing: 1, MissingOnHub: 1, ToFetch: 0 }, $"ancien hub : demande une fois, puis note manquant [{tablet.LastFiles}]");

    await tablet.Sync();
    Check(tablet.LastFiles is { Missing: 0, MissingOnHub: 1 }, "ancien hub : pas redemande avant un jour");
    tablet.FilesClock = DateTime.UtcNow.AddHours(25);
    await tablet.Sync();
    Check(tablet.LastFiles is { Missing: 1, MissingOnHub: 1 }, "ancien hub : redemande le lendemain");

    // The listing changes (another content under that path): asked for at once.
    pc.AddPhoto("media/photo/fantome.jpg", ghost, "Fantome vrai"); // its content finally reaches the hub (same listing)
    await pc.Sync();
    tablet.FilesClock = null;
    await tablet.Sync();
    Check(tablet.LastFiles.MissingOnHub == 1, "meme liste, meme contenu, ancien hub : on attend encore le lendemain");
    await phone.Sync();
    Check(phone.FileBytes("media/photo/fantome.jpg") is not null && phone.LastFiles.MissingOnHub == 0 && FileSync.MissingOnHubCount(phone.DbPath) == 0,
        $"hub recent : le fichier envoye apres coup arrive tout de suite [{phone.LastFiles}]");
    pc.Sql($"UPDATE sync_file SET Hash = '{Sha(a)}' WHERE Path = 'media/photo/fantome.jpg'");
    await pc.Sync();
    await tablet.Sync();
    Check(tablet.FileBytes("media/photo/fantome.jpg") is { } changed && changed.SequenceEqual(a), "ancien hub : une liste qui change est redemandee tout de suite");
});

await Scenario("20. Versions de photos : une version gardee a part, deplacee d'album, l'original supprime", async lab =>
{
    // The real catalogue's albums and photos (Photo.VersionOfId points at another photo), the Lab's other tables.
    var tables = Lab.Tables.Where(t => t.EntityType is "Recipe" or "JournalEntry")
        .Concat(AkashicCatalog.Tables.Where(t => t.EntityType is "PhotoAlbum" or "Photo"))
        .Append(FileSync.IndexTable).ToList();
    const string album = "CREATE TABLE PhotoAlbum (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL);";
    const string columns = "Id INTEGER PRIMARY KEY AUTOINCREMENT, ImagePath TEXT NOT NULL, Title TEXT NOT NULL DEFAULT '', Description TEXT NOT NULL DEFAULT '', " +
                           "TakenDate TEXT, Tags TEXT NOT NULL DEFAULT '', IsFavorite INTEGER NOT NULL DEFAULT 0, ";
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var old = await lab.Device("ancien");
    // The PC's schema (SchemaInitializer, the column added by ALTER as on an existing database), the phone's (Room v12:
    // no foreign keys), and an app from before the column.
    pc.Sql("DROP TABLE Photo;" + album + "CREATE TABLE Photo (" + columns +
           "AlbumId INTEGER REFERENCES PhotoAlbum(Id) ON DELETE SET NULL, ImportedAt TEXT NOT NULL);" +
           "ALTER TABLE Photo ADD COLUMN VersionOfId INTEGER REFERENCES Photo(Id) ON DELETE SET NULL;");
    phone.Sql("DROP TABLE Photo;" + album + "CREATE TABLE Photo (" + columns + "AlbumId INTEGER, ImportedAt TEXT NOT NULL, VersionOfId INTEGER);");
    old.Sql("DROP TABLE Photo;" + album + "CREATE TABLE Photo (" + columns + "AlbumId INTEGER, ImportedAt TEXT NOT NULL);");
    foreach (var d in new[] { pc, phone, old }) d.UseCatalogue(tables);

    void File(Device d, string path, byte[] content)
    {
        var full = Path.Combine(d.BaseDir, path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, content);
    }
    var original = new byte[30_000]; new Random(5).NextBytes(original);
    var edited = new byte[28_000]; new Random(6).NextBytes(edited);

    // The phone already has a photo of its own: row ids differ from the PC's.
    File(phone, "media/archive/tel.jpg", [9, 9, 9]);
    phone.Sql("INSERT INTO Photo (ImagePath, Title, ImportedAt) VALUES ('media/archive/tel.jpg', 'Telephone', '2026-12-01T09:00:00')");

    // On the PC: a photo, one edit of it (a file of its « Versions »), and that edit kept apart in another album.
    pc.Sql("INSERT INTO PhotoAlbum (Name, CreatedAt) VALUES ('Vacances', '2026-12-01T10:00:00'), ('Famille', '2026-12-01T10:00:01')");
    File(pc, @"media\archive\plage.jpg", original);
    File(pc, @"media\archive\plage.jpg.edit-1a2b3c4d.jpg", edited);
    pc.Sql(@"INSERT INTO Photo (ImagePath, Title, AlbumId, ImportedAt) VALUES ('media\archive\plage.jpg.edit-1a2b3c4d.jpg', 'Plage', 1, '2026-12-01T11:00:00')");
    File(pc, @"media\archive\plage-9f8e7d6c.jpg", edited); // the copy PhotoVersions.KeepApart makes
    pc.Sql(@"INSERT INTO Photo (ImagePath, Title, AlbumId, ImportedAt, VersionOfId) VALUES ('media\archive\plage-9f8e7d6c.jpg', 'Plage', 2, '2026-12-03T12:00:00', 1)");

    await pc.Sync(); await phone.Sync(); await old.Sync(); await pc.Sync();
    const string apart = @"ImagePath = 'media\archive\plage-9f8e7d6c.jpg'";
    var phoneOriginal = phone.Long(@"SELECT Id FROM Photo WHERE ImagePath = 'media\archive\plage.jpg.edit-1a2b3c4d.jpg'");
    Check(phone.Long($"SELECT COUNT(*) FROM Photo WHERE {apart}") == 1 && phoneOriginal != 1
          && phone.Long($"SELECT VersionOfId FROM Photo WHERE {apart}") == phoneOriginal,
        $"la version gardee a part arrive sur le telephone, liee a SA ligne de l'original (id {phoneOriginal}, 1 sur le PC)");
    Check(phone.FileBytes("media/archive/plage-9f8e7d6c.jpg")?.SequenceEqual(edited) == true,
        "son fichier (une copie sous un nom neuf) arrive aussi, identique");
    Check(phone.Long($"SELECT COUNT(*) FROM Photo p JOIN PhotoAlbum a ON a.Id = p.AlbumId WHERE {apart.Replace("ImagePath", "p.ImagePath")} AND a.Name = 'Famille'") == 1,
        "dans l'album choisi (Famille)");
    Check(old.Long($"SELECT COUNT(*) FROM Photo WHERE {apart}") == 1, "une app d'avant la colonne recoit la photo sans erreur (le lien est ignore)");

    // The older app edits it: the link it does not know stays as it was elsewhere.
    old.Sql($"UPDATE Photo SET Title = 'Plage (copie)' WHERE {apart}");
    await old.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Text($"SELECT Title FROM Photo WHERE {apart}") == "Plage (copie)" && pc.Long($"SELECT VersionOfId FROM Photo WHERE {apart}") == 1
          && phone.Long($"SELECT VersionOfId FROM Photo WHERE {apart}") == phoneOriginal,
        "modifiee par l'ancienne app : le titre passe, le lien reste sur le PC et le telephone");

    // Moved to another album on the phone: the PC sees it.
    phone.Sql($"UPDATE Photo SET AlbumId = (SELECT Id FROM PhotoAlbum WHERE Name = 'Vacances') WHERE {apart}");
    await phone.Sync(); await pc.Sync();
    Check(pc.Long($"SELECT AlbumId FROM Photo WHERE {apart}") == 1, "deplacee dans Vacances sur le telephone : le PC la voit dans Vacances");

    // Kept apart on the phone, the new row written before the one it points at (the engine must not lose the link).
    File(phone, "media/archive/port-11111111.jpg", [1, 1]);
    File(phone, "media/archive/port.jpg", [2, 2]);
    var next = phone.Long("SELECT MAX(Id) FROM Photo") + 1;
    phone.Sql($"INSERT INTO Photo (ImagePath, Title, ImportedAt, VersionOfId) VALUES ('media/archive/port-11111111.jpg', 'Port', '2026-12-03T13:00:00', {next + 1})");
    phone.Sql("INSERT INTO Photo (ImagePath, Title, ImportedAt) VALUES ('media/archive/port.jpg', 'Port', '2026-12-03T12:59:00')");
    await phone.Sync(); await pc.Sync();
    Check(pc.Long("SELECT VersionOfId FROM Photo WHERE ImagePath = 'media/archive/port-11111111.jpg'") == pc.Long("SELECT Id FROM Photo WHERE ImagePath = 'media/archive/port.jpg'")
          && pc.Long("SELECT COUNT(*) FROM Photo WHERE ImagePath = 'media/archive/port-11111111.jpg' AND VersionOfId IS NOT NULL") == 1,
        "une version et son original envoyes ensemble (la version d'abord) : le lien est traduit sur le PC");

    // The original deleted on the PC: the version stays, its link goes empty, everywhere.
    pc.Sql(@"DELETE FROM Photo WHERE ImagePath = 'media\archive\plage.jpg.edit-1a2b3c4d.jpg'");
    Check(pc.Long($"SELECT COUNT(*) FROM Photo WHERE {apart} AND VersionOfId IS NULL") == 1, "(le PC applique ON DELETE SET NULL)");
    await pc.Sync(); await phone.Sync(); await old.Sync(); await pc.Sync();
    Check(phone.Long($"SELECT COUNT(*) FROM Photo WHERE ImagePath = 'media\\archive\\plage.jpg.edit-1a2b3c4d.jpg'") == 0
          && phone.Long($"SELECT COUNT(*) FROM Photo WHERE {apart} AND VersionOfId IS NULL") == 1
          && phone.FileBytes("media/archive/plage-9f8e7d6c.jpg")?.SequenceEqual(edited) == true,
        "original supprime : la version reste sur le telephone, avec son fichier, son lien vide");
    Check(old.Long($"SELECT COUNT(*) FROM Photo WHERE {apart}") == 1, "et sur l'ancienne app");

    // The phone deletes an original (no foreign key there: the app empties the links itself, as PhotoDao does).
    var port = phone.Long("SELECT Id FROM Photo WHERE ImagePath = 'media/archive/port.jpg'");
    phone.Sql($"UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = {port}; DELETE FROM Photo WHERE Id = {port}");
    await phone.Sync(); await pc.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM Photo WHERE ImagePath = 'media/archive/port-11111111.jpg' AND VersionOfId IS NULL") == 1
          && pc.Long("SELECT COUNT(*) FROM Photo WHERE ImagePath = 'media/archive/port.jpg'") == 0,
        "original supprime sur le telephone : la version reste sur le PC, lien vide");
    await old.Sync();
    var quiet = new[] { await pc.Sync(), await phone.Sync(), await old.Sync(), await pc.Sync() };
    Check(quiet.All(r => r.NothingToDo), $"plus rien a echanger [{string.Join(" | ", quiet.Select(r => r.ToString()))}]");
    Check(pc.Long("SELECT COUNT(*) FROM sync_failed") == 0 && phone.Long("SELECT COUNT(*) FROM sync_failed") == 0 && old.Long("SELECT COUNT(*) FROM sync_failed") == 0,
        "aucune ligne refusee nulle part");
});

await Scenario("20b. Versions d'une recette : le lien et le nom voyagent, l'originale supprimee", async lab =>
{
    var tables = Lab.Tables.Where(t => t.EntityType is "JournalEntry").Concat(AkashicCatalog.Tables.Where(t => t.EntityType is "Recipe")).ToList();
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var old = await lab.Device("ancien"); // an app from before the columns
    pc.Sql("ALTER TABLE Recipe ADD COLUMN VersionOfId INTEGER REFERENCES Recipe(Id) ON DELETE SET NULL; ALTER TABLE Recipe ADD COLUMN VersionName TEXT NOT NULL DEFAULT '';");
    phone.Sql("ALTER TABLE Recipe ADD COLUMN VersionOfId INTEGER; ALTER TABLE Recipe ADD COLUMN VersionName TEXT NOT NULL DEFAULT '';");
    foreach (var d in new[] { pc, phone, old }) d.UseCatalogue(tables);
    phone.Sql("INSERT INTO Recipe (Title, Ingredients, Instructions, Notes, Tags, CreatedAt) VALUES ('A part', '', '', '', '', '2026-12-01T08:00:00')"); // other row ids than the PC's
    pc.Sql("INSERT INTO Recipe (Title, Ingredients, Instructions, Notes, Tags, CreatedAt, VersionName) VALUES ('Passion', 'soja', '', '', '', '2026-12-01T09:00:00', 'Vegan')");
    pc.Sql("INSERT INTO Recipe (Title, Ingredients, Instructions, Notes, Tags, CreatedAt, VersionName, VersionOfId) VALUES ('Passion', 'creme', '', '', '', '2026-12-01T09:00:01', 'Classique', 1)");
    foreach (var d in new[] { pc, phone, old, pc, phone }) await d.Sync();
    const string classic = "Ingredients = 'creme'";
    Check(phone.Long($"SELECT COUNT(*) FROM Recipe v JOIN Recipe o ON o.Id = v.VersionOfId WHERE v.VersionName = 'Classique' AND o.VersionName = 'Vegan' AND o.Id <> 1") == 1,
        "la version arrive liee a son originale, sous les numeros du telephone");
    old.Sql($"UPDATE Recipe SET Notes = 'note' WHERE {classic}");
    foreach (var d in new[] { old, pc, phone }) await d.Sync();
    Check(pc.Long($"SELECT COUNT(*) FROM Recipe WHERE {classic} AND Notes = 'note' AND VersionOfId = 1 AND VersionName = 'Classique'") == 1,
        "modifiee sur une ancienne appli : le lien et le nom restent");
    pc.Sql("DELETE FROM Recipe WHERE Id = 1");
    foreach (var d in new[] { pc, phone, old }) await d.Sync();
    Check(phone.Long($"SELECT COUNT(*) FROM Recipe WHERE {classic} AND VersionOfId IS NULL") == 1 && phone.Long("SELECT COUNT(*) FROM Recipe WHERE VersionName = 'Vegan'") == 0,
        "originale supprimee : l'autre version reste, seule");
});

await Scenario("21. Corbeille Akashic : supprimer, restaurer, vider, et une modification pendant ce temps", async lab =>
{
    // Room v13 / SchemaInitializer: `DeletedAt` on the items that go to the bin; JournalPhoto (no column of its own)
    // follows its entry. The PC's JournalPhoto has its foreign key (ON DELETE CASCADE), the phone's has none.
    var tables = Lab.Tables.Concat(new SyncTable[]
    {
        new("JournalPhoto", "JournalPhoto") { Refs = new Dictionary<string, string> { ["EntryId"] = "JournalEntry" }, RequiredRefs = ["EntryId"], MatchColumns = ["EntryId", "ImagePath"] },
    }).ToList();
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var old = await lab.Device("ancien"); // an app from before the bin: no DeletedAt column
    pc.Sql("CREATE TABLE JournalPhoto (Id INTEGER PRIMARY KEY AUTOINCREMENT, EntryId INTEGER NOT NULL REFERENCES JournalEntry(Id) ON DELETE CASCADE, ImagePath TEXT NOT NULL);");
    phone.Sql("CREATE TABLE JournalPhoto (Id INTEGER PRIMARY KEY AUTOINCREMENT, EntryId INTEGER NOT NULL, ImagePath TEXT NOT NULL);");
    old.Sql("CREATE TABLE JournalPhoto (Id INTEGER PRIMARY KEY AUTOINCREMENT, EntryId INTEGER NOT NULL, ImagePath TEXT NOT NULL);");
    foreach (var d in new[] { pc, phone })
        d.Sql("ALTER TABLE JournalEntry ADD COLUMN DeletedAt TEXT; ALTER TABLE Photo ADD COLUMN DeletedAt TEXT; ALTER TABLE Recipe ADD COLUMN DeletedAt TEXT;");
    foreach (var d in new[] { pc, phone, old }) d.UseCatalogue(tables);
    string? Binned(Device d, string sql) => d.Text(sql);
    long Photos(Device d, string day) => d.Long($"SELECT COUNT(*) FROM JournalPhoto p JOIN JournalEntry e ON e.Id = p.EntryId WHERE substr(e.EntryDate, 1, 10) = '{day}'");

    var picture = new byte[20_000]; new Random(21).NextBytes(picture);
    pc.WriteDay("2026-12-01", "Marche au bord de l'Erdre.");
    pc.Sql("INSERT INTO JournalPhoto (EntryId, ImagePath) SELECT Id, 'media/journal/a.jpg' FROM JournalEntry; INSERT INTO JournalPhoto (EntryId, ImagePath) SELECT Id, 'media/journal/b.jpg' FROM JournalEntry;");
    pc.AddPhoto("media/photos/erdre.jpg", picture, "Erdre");
    pc.WriteDay("2026-12-02", "Cuisine : taboule.");
    await pc.Sync(); await phone.Sync(); await old.Sync();
    Check(Photos(phone, "2026-12-01") == 2 && phone.FileBytes("media/photos/erdre.jpg")?.SequenceEqual(picture) == true, "(depart : l'entree, ses 2 photos et la photo des Archives sont sur le telephone)");

    // ---- Deleted on the phone: in the PC's bin, children and files untouched.
    phone.Sql("UPDATE JournalEntry SET DeletedAt = '2026-12-03T10:00:00' WHERE substr(EntryDate, 1, 10) = '2026-12-01'; UPDATE Photo SET DeletedAt = '2026-12-03T10:00:05'");
    var r = await phone.Sync();
    Check(r.PushedDeletes == 0 && r.Pushed == 2, $"mettre a la corbeille envoie deux modifications, aucune suppression [{r}]");
    await pc.Sync();
    Check(Binned(pc, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-01'") == "2026-12-03T10:00:00"
          && Binned(pc, "SELECT DeletedAt FROM Photo") == "2026-12-03T10:00:05", "supprimes sur le telephone -> dans la corbeille du PC");
    Check(Photos(pc, "2026-12-01") == 2 && pc.FileBytes("media/photos/erdre.jpg")?.SequenceEqual(picture) == true, "les photos de l'entree et le fichier restent sur le PC");
    var tablet = await lab.Device("tablette");
    tablet.Sql("CREATE TABLE JournalPhoto (Id INTEGER PRIMARY KEY AUTOINCREMENT, EntryId INTEGER NOT NULL, ImagePath TEXT NOT NULL);" +
               "ALTER TABLE JournalEntry ADD COLUMN DeletedAt TEXT; ALTER TABLE Photo ADD COLUMN DeletedAt TEXT; ALTER TABLE Recipe ADD COLUMN DeletedAt TEXT;");
    tablet.UseCatalogue(tables);
    await tablet.Sync();
    Check(Binned(tablet, "SELECT DeletedAt FROM Photo") is not null && tablet.FileBytes("media/photos/erdre.jpg")?.SequenceEqual(picture) == true && Photos(tablet, "2026-12-01") == 2,
        "un nouvel appareil recoit les elements de la corbeille, avec leurs enfants et leurs fichiers");

    // ---- Restored on the PC: back on the phone with its children and files.
    pc.Sql("UPDATE JournalEntry SET DeletedAt = NULL; UPDATE Photo SET DeletedAt = NULL");
    await pc.Sync(); await phone.Sync();
    Check(Binned(phone, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-01'") is null && Binned(phone, "SELECT DeletedAt FROM Photo") is null
          && Photos(phone, "2026-12-01") == 2 && phone.FileBytes("media/photos/erdre.jpg")?.SequenceEqual(picture) == true,
        "restaures sur le PC -> de retour sur le telephone, avec les photos de l'entree et le fichier");
    Check((await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo, "plus rien a echanger");

    // ---- Edit vs bin, both orders: the edit wins (as it beats a delete), nothing is lost.
    phone.Sql("UPDATE JournalEntry SET DeletedAt = '2026-12-03T11:00:00' WHERE substr(EntryDate, 1, 10) = '2026-12-02'");
    pc.RewriteDay("2026-12-02", "Cuisine : taboule et houmous.");
    await pc.Sync(); r = await phone.Sync(); await pc.Sync();
    Check(phone.Day("2026-12-02").SequenceEqual(["Cuisine : taboule et houmous."]) && Binned(phone, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-02'") is null
          && Binned(pc, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-02'") is null && r.Conflicts >= 1,
        "modifiee sur le PC pendant que le telephone la mettait a la corbeille (le PC d'abord) : la modification gagne, l'entree reste");
    pc.Sql("UPDATE JournalEntry SET DeletedAt = '2026-12-03T11:30:00' WHERE substr(EntryDate, 1, 10) = '2026-12-02'");
    phone.RewriteDay("2026-12-02", "Cuisine : taboule, houmous, falafels.");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.Day("2026-12-02").SequenceEqual(["Cuisine : taboule, houmous, falafels."]) && Binned(pc, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-02'") is null
          && Binned(phone, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-02'") is null,
        "dans l'autre ordre (la corbeille d'abord) : la modification gagne aussi");
    Check(pc.SetAside().Count == 0 && phone.SetAside().Count == 0 && (await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo,
        "rien n'est mis de cote, plus rien a echanger");

    // ---- An app from before the bin: sees a binned item as any other; its edit does not take it out of the bin.
    pc.Sql("UPDATE JournalEntry SET DeletedAt = '2026-12-03T12:00:00' WHERE substr(EntryDate, 1, 10) = '2026-12-02'");
    await pc.Sync(); await old.Sync();
    Check(old.Day("2026-12-02").Count == 1, "(une ancienne version montre encore l'element : elle ne connait pas la corbeille)");
    old.RewriteDay("2026-12-02", "Edite par l'ancienne version.");
    await old.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Day("2026-12-02").SequenceEqual(["Edite par l'ancienne version."]) && Binned(pc, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-02'") == "2026-12-03T12:00:00"
          && Binned(phone, "SELECT DeletedAt FROM JournalEntry WHERE substr(EntryDate, 1, 10) = '2026-12-02'") == "2026-12-03T12:00:00",
        "sa modification arrive, l'element reste dans la corbeille (la colonne qu'elle ignore n'est pas effacee)");

    // ---- 30 days later the phone removes it for good (AkashicBin.Purge: children, then the row): gone everywhere.
    phone.Sql("UPDATE JournalEntry SET DeletedAt = '2026-11-01T09:00:00' WHERE substr(EntryDate, 1, 10) = '2026-12-01'");
    await phone.Sync(); await pc.Sync();
    phone.Sql("DELETE FROM JournalPhoto WHERE EntryId IN (SELECT Id FROM JournalEntry WHERE DeletedAt < '2026-11-03T09:00:00');" +
              "DELETE FROM JournalEntry WHERE DeletedAt < '2026-11-03T09:00:00'");
    r = await phone.Sync();
    await pc.Sync(); await tablet.Sync(); await old.Sync();
    Check(r.PushedDeletes == 3, $"le retrait definitif envoie l'entree et ses 2 photos comme des suppressions [{r}]");
    Check(pc.Day("2026-12-01").Count == 0 && Photos(pc, "2026-12-01") == 0 && pc.Long("SELECT COUNT(*) FROM JournalPhoto") == 0
          && tablet.Day("2026-12-01").Count == 0 && tablet.Long("SELECT COUNT(*) FROM JournalPhoto") == 0 && old.Day("2026-12-01").Count == 0,
        "apres 30 jours : partie de partout, avec ses photos");
    Check(pc.Day("2026-12-02").Count == 1 && pc.SetAside().Count == 0 && (await pc.Sync()).NothingToDo && (await phone.Sync()).NothingToDo,
        "le reste ne bouge pas, plus rien a echanger");
});

await Scenario("7. Usage melange (30 tirages aleatoires)", async lab =>
{
    var bad = 0;
    for (var seed = 1; seed <= 30; seed++)
    {
        var rng = new Random(seed);
        var pc = await lab.Device($"pc{seed}");
        var phone = await lab.Device($"tel{seed}");
        var devices = new[] { pc, phone };
        for (var step = 0; step < 40; step++)
        {
            var d = devices[rng.Next(2)];
            var titles = d.Titles().Where(t => t.StartsWith($"S{seed}-")).ToList();
            switch (rng.Next(8))
            {
                case 0 or 1: d.Add($"S{seed}-{step}"); break;
                case 2 or 3 when titles.Count > 0: d.Edit(titles[rng.Next(titles.Count)], notes: $"{d.Name} pas {step}"); break;
                case 4 when titles.Count > 0: d.DeleteByTitle(titles[rng.Next(titles.Count)]); break;
                default: await d.Sync(); break;
            }
        }
        foreach (var d in devices.OrderBy(_ => rng.Next())) await d.Sync();
        foreach (var d in devices) await d.Sync();
        if (pc.Dump() != phone.Dump() || !(await pc.Sync()).NothingToDo) bad++;
    }
    Check(bad == 0, "30 tirages d'ajouts, modifs, suppressions et synchros dans le desordre : PC et telephone toujours identiques");
});

await Scenario("Boite de travail : le PC fait le travail sans les cles du profil", async lab =>
{
    using var pcKey = System.Security.Cryptography.RSA.Create(3072);
    using var pc = new CacheClient(lab.Address.ToString(), await lab.TokenAsync("pc-box"), ComputeBox.Keys, "pc");
    using var phone = new CacheClient(lab.Address.ToString(), await lab.TokenAsync("phone-box"), ComputeBox.Keys, "phone");
    var spki = pcKey.ExportSubjectPublicKeyInfo();

    await pc.PutAsync(ComputeBox.OfferName, ComputeBox.Offer(spki, "PC", edits: true), ComputeBox.OfferLabel);
    var offer = System.Text.Json.Nodes.JsonNode.Parse(await phone.GetAsync(ComputeBox.OfferName) ?? Array.Empty<byte>())!;
    Check(Convert.FromBase64String((string)offer["key"]!).SequenceEqual(spki) && (bool)offer["edits"]!, "l'annonce du PC (sa cle publique) est lue par le telephone");

    var picture = System.Security.Cryptography.RandomNumberGenerator.GetBytes(50_000);
    var name = ComputeBox.NewJobName();
    var request = new System.Text.Json.Nodes.JsonObject { ["kind"] = "edit", ["prompt"] = "un ciel rose", ["mask"] = null, ["erase"] = false };
    var (jobBytes, oneTime) = ComputeBox.SealJob(spki, name, ComputeBox.Pack(request, picture));
    await phone.PutAsync(name, jobBytes, ComputeBox.JobLabel);
    Check(jobBytes.AsSpan().IndexOf(picture.AsSpan(0, 64)) < 0 && jobBytes.AsSpan().IndexOf("ciel"u8) < 0, "la demande deposee ne laisse voir ni l'image ni la consigne");

    var listed = (await pc.ListAsync()).Where(o => o.Label == ComputeBox.JobLabel).ToList();
    Check(listed.Count == 1 && listed[0].Name == name, "le PC trouve la demande dans la boite");
    var opened = ComputeBox.OpenJob(pcKey, name, (await pc.GetAsync(name))!);
    Check(opened is not null, "le PC ouvre la demande avec sa cle");
    var (json, data) = ComputeBox.Unpack(opened!.Value.Plain);
    Check((string?)json["prompt"] == "un ciel rose" && data.SequenceEqual(picture) && opened.Value.Key.SequenceEqual(oneTime), "consigne, image et cle a usage unique intactes");
    using (var other = System.Security.Cryptography.RSA.Create(3072))
        Check(ComputeBox.OpenJob(other, name, jobBytes) is null, "un autre PC ne peut pas l'ouvrir");
    Check(ComputeBox.OpenJob(pcKey, ComputeBox.NewJobName(), jobBytes) is null, "deplacee sous un autre nom, elle ne s'ouvre plus");

    var result = System.Security.Cryptography.RandomNumberGenerator.GetBytes(80_000);
    var resultBytes = ComputeBox.SealResult(opened.Value.Key, name, ComputeBox.Pack(new System.Text.Json.Nodes.JsonObject { ["error"] = null }, result));
    await pc.PutAsync(ComputeBox.ResultName(name), resultBytes, ComputeBox.ResultLabel);
    await pc.DeleteAsync(name);
    var back = await phone.GetAsync(ComputeBox.ResultName(name));
    var plainBack = back is null ? null : ComputeBox.OpenResult(oneTime, name, back);
    Check(plainBack is not null && ComputeBox.Unpack(plainBack).Data.SequenceEqual(result) && ComputeBox.Unpack(plainBack).Json["error"] is null,
        "le telephone ouvre le resultat avec sa cle a usage unique");
    Check(ComputeBox.OpenResult(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32), name, back!) is null, "sans cette cle, le resultat ne s'ouvre pas");
    Check(await pc.GetAsync(name) is null, "la demande a quitte la boite une fois faite");

    if (OperatingSystem.IsWindows())
    {
        var keyName = "Akashic smoke " + Guid.NewGuid().ToString("N");
        var p = new System.Security.Cryptography.CngKeyCreationParameters { ExportPolicy = System.Security.Cryptography.CngExportPolicies.None, KeyUsage = System.Security.Cryptography.CngKeyUsages.Decryption };
        p.Parameters.Add(new System.Security.Cryptography.CngProperty("Length", BitConverter.GetBytes(3072), System.Security.Cryptography.CngPropertyOptions.None));
        using var cng = System.Security.Cryptography.CngKey.Create(System.Security.Cryptography.CngAlgorithm.Rsa, keyName, p);
        try
        {
            using var rsa = new System.Security.Cryptography.RSACng(cng);
            var pub = rsa.ExportSubjectPublicKeyInfo();
            var n2 = ComputeBox.NewJobName();
            var (b2, k2) = ComputeBox.SealJob(pub, n2, ComputeBox.Pack(request, picture));
            var o2 = ComputeBox.OpenJob(rsa, n2, b2);
            Check(o2 is not null && o2.Value.Key.SequenceEqual(k2), "cle du PC dans le magasin de Windows (non exportable) : elle ouvre les demandes");
            var exported = false;
            try { rsa.ExportPkcs8PrivateKey(); exported = true; } catch (System.Security.Cryptography.CryptographicException) { }
            Check(!exported, "la cle privee du PC ne peut pas etre sortie de Windows");
        }
        finally { cng.Delete(); }
    }

    // Vectors for the phone's test (ComputeBoxFormatTest): written when asked.
    if (Environment.GetEnvironmentVariable("AKASHIC_BOX_VECTOR") is { Length: > 0 } vectorPath)
    {
        var vector = new System.Text.Json.Nodes.JsonObject
        {
            ["store_id"] = ComputeBox.Keys.StoreId,
            ["proof"] = ComputeBox.Keys.Proof,
            ["offer_name"] = ComputeBox.OfferName,
            ["result_name"] = ComputeBox.ResultName(name),
            ["private_key"] = Convert.ToBase64String(pcKey.ExportPkcs8PrivateKey()),
            ["public_key"] = Convert.ToBase64String(spki),
            ["job_name"] = name,
            ["job"] = Convert.ToBase64String(jobBytes),
            ["one_time_key"] = Convert.ToBase64String(oneTime),
            ["picture_sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(picture)).ToLowerInvariant(),
            ["result"] = Convert.ToBase64String(resultBytes),
            ["result_sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(result)).ToLowerInvariant(),
        };
        File.WriteAllText(vectorPath, vector.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"    vecteurs ecrits dans {vectorPath}");
    }
    // A job sealed by the phone's test (written there): the PC's side opens it.
    if (Environment.GetEnvironmentVariable("AKASHIC_BOX_FROM_PHONE") is { Length: > 0 } fromPhone && File.Exists(fromPhone))
    {
        var v = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fromPhone))!;
        using var key = System.Security.Cryptography.RSA.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String((string)v["private_key"]!), out _);
        var jn = (string)v["job_name"]!;
        var o3 = ComputeBox.OpenJob(key, jn, Convert.FromBase64String((string)v["job"]!));
        var ok = o3 is not null && (string?)ComputeBox.Unpack(o3.Value.Plain).Json["prompt"] == (string?)v["prompt"];
        var r3 = ComputeBox.OpenResult(Convert.FromBase64String((string)v["one_time_key"]!), jn, Convert.FromBase64String((string)v["result"]!));
        Check(ok && r3 is not null, "une demande et un resultat scelles par le telephone s'ouvrent cote PC");
    }
});

await Scenario("Documents : scelles partout, partages entre appareils par la phrase", async lab =>
{
    var keys = CacheKeys.FromMaster(PapersKey.Derive("une phrase de test"));
    var root = Path.Combine(Path.GetTempPath(), "akashic-papers-" + Guid.NewGuid().ToString("N"));
    try
    {
        using var pcHub = new CacheClient(lab.Address.ToString(), await lab.TokenAsync("pc-papers"), keys, "pc");
        using var phoneHub = new CacheClient(lab.Address.ToString(), await lab.TokenAsync("phone-papers"), keys, "phone");
        var pc = new PapersStore(Path.Combine(root, "pc"), keys, () => pcHub);
        var scan = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 passeport de test " + new string('x', 5000));
        var doc = await pc.AddAsync(scan, "Passeport", "Identité", ".pdf", "2031-05-02", "");
        Check(Directory.GetFiles(Path.Combine(root, "pc")).All(f => File.ReadAllBytes(f).AsSpan().IndexOf("passeport"u8) < 0 && File.ReadAllBytes(f).AsSpan().IndexOf("Passeport"u8) < 0),
            "sur le disque, ni le contenu ni le titre ne se lisent");
        Check(await pc.SyncAsync() is null, "envoi au serveur");
        foreach (var o in await pcHub.ListAsync())
            Check((await pcHub.GetAsync(o.Name))!.AsSpan().IndexOf("asseport"u8) < 0, "sur le serveur, l'objet " + o.Name[..8] + " ne laisse rien lire");

        var phone = new PapersStore(Path.Combine(root, "phone"), keys, () => phoneHub);
        Check(await phone.SyncAsync() is null && phone.Docs.Count == 1 && phone.Docs[0].Title == "Passeport" && phone.Docs[0].Expires == "2031-05-02", "l'autre appareil retrouve le document avec la meme phrase");
        Check((await phone.ReadAsync(phone.Docs[0]))?.SequenceEqual(scan) == true, "et son contenu, intact");

        await phone.UpdateAsync(phone.Docs[0] with { Title = "Passeport (renouvele)" });
        Check(await phone.SyncAsync() is null && await pc.SyncAsync() is null && pc.Docs[0].Title == "Passeport (renouvele)", "une modification revient sur le premier appareil");

        var otherKeys = CacheKeys.FromMaster(PapersKey.Derive("une autre phrase"));
        using var otherHub = new CacheClient(lab.Address.ToString(), await lab.TokenAsync("other-papers"), otherKeys, "other");
        Check(await new PapersStore(Path.Combine(root, "other"), otherKeys, () => otherHub).ExistsOnHubAsync() == HubPresence.Absent, "une autre phrase ne trouve pas d'espace sur le serveur");
        var other = new PapersStore(Path.Combine(root, "other"), otherKeys, () => otherHub);
        Check(other.Docs.Count == 0 && await other.SyncAsync() is null && other.Docs.Count == 0, "une autre phrase n'ouvre rien (un espace vide, a part)");
    Check(await pc.ExistsOnHubAsync() == HubPresence.Exists, "la bonne phrase retrouve son espace sur le serveur");
        // A folder dropped from the Explorer: its PDFs and pictures, subfolders too; or the reason nothing comes.
        var dropDir = Path.Combine(root, "depot");
        Directory.CreateDirectory(Path.Combine(dropDir, "impots", "2026"));
        File.WriteAllText(Path.Combine(dropDir, "bail.pdf"), "x");
        File.WriteAllText(Path.Combine(dropDir, "impots", "2026", "avis.JPG"), "x");
        File.WriteAllText(Path.Combine(dropDir, "desktop.ini"), "x");
        var textOnly = Path.Combine(root, "notes");
        Directory.CreateDirectory(textOnly);
        File.WriteAllText(Path.Combine(textOnly, "a.txt"), "x");
        var (fromFolder, noWhy) = PapersStore.Dropped([dropDir]);
        var (none, why) = PapersStore.Dropped([textOnly]);
        Check(noWhy is null && fromFolder.Count == 2 && fromFolder.Any(f => f.EndsWith("avis.JPG")) && fromFolder.Any(f => f.EndsWith("bail.pdf"))
              && none.Count == 0 && why?.Contains("Aucun PDF") == true,
            "un dossier déposé : ses PDF et images (sous-dossiers compris), sinon la raison");
        // A hub that cannot tell is never « nothing there »: no new space offered, and the right cause given.
        using (var unknownToken = new CacheClient(lab.Address.ToString(), "jeton-inconnu", keys, "revoked"))
        {
            var revoked = new PapersStore(Path.Combine(root, "revoked"), keys, () => unknownToken);
            Check(await revoked.ExistsOnHubAsync() == HubPresence.Unlinked && (await revoked.SyncAsync())?.Contains("plus relié") == true,
                "un appareil plus relié au serveur (401) : « plus relié », pas « aucun document »");
        }
        using (var downHub = new CacheClient("http://127.0.0.1:9/", "jeton", keys, "down"))
        {
            var down = new PapersStore(Path.Combine(root, "down"), keys, () => downHub);
            Check(await down.ExistsOnHubAsync() == HubPresence.Unreachable && (await down.SyncAsync())?.Contains("injoignable") == true
                  && PapersHubText.Problem(HubPresence.Unreachable) is not null && PapersHubText.Problem(HubPresence.Absent) is null,
                "un serveur injoignable : « injoignable, réessaie », pas « aucun document »");
        }

        // « Supprimer »: to the documents' bin, everywhere, still sealed; restored, it is back everywhere.
        await pc.DeleteAsync(doc.Id);
        Check(await pc.SyncAsync() is null && await phone.SyncAsync() is null && phone.Docs.Count == 0 && phone.Binned.Count == 1
              && (await pcHub.ListAsync()).Count == 2, "corbeille des documents : supprimé partout, le fichier scellé reste");
        Check(PapersStore.DaysLeft(phone.Binned[0], DateTime.UtcNow) == 30 && PapersStore.DaysLeft(phone.Binned[0], DateTime.UtcNow.AddDays(31)) == 0,
            "corbeille des documents : 30 jours");
        // An edit made from a copy taken before the bin arrived keeps it in the bin (it would win the merge elsewhere).
        var stale = phone.Binned[0] with { Binned = null, Title = "Passeport (modifié)" };
        await phone.UpdateAsync(stale);
        Check(phone.Binned.Count == 1 && phone.Binned[0].Title == "Passeport (modifié)" && phone.Docs.Count == 0
              && await phone.SyncAsync() is null && await pc.SyncAsync() is null && pc.Docs.Count == 0 && pc.Binned.Count == 1,
            "une modification ne sort pas un document de la corbeille");
        await phone.RestoreAsync(doc.Id);
        Check(await phone.SyncAsync() is null && await pc.SyncAsync() is null && pc.Docs.Count == 1 && pc.Binned.Count == 0, "corbeille des documents : restauré partout");
        await pc.DeleteAsync(doc.Id);
        Check(!await pc.PurgeExpiredAsync(DateTime.UtcNow.AddDays(29)) && pc.Binned.Count == 1, "corbeille des documents : à 29 jours, il attend encore");
        Check(await pc.PurgeExpiredAsync(DateTime.UtcNow.AddDays(31)) && pc.Binned.Count == 0 && pc.Docs.Count == 0, "corbeille des documents : après 30 jours, il part pour de bon");
        Check(await pc.SyncAsync() is null && await phone.SyncAsync() is null && phone.Docs.Count == 0 && phone.Binned.Count == 0, "une suppression va partout");
        Check((await pcHub.ListAsync()).Count == 1, "le fichier a quitte le serveur (reste l'index)");
        Check(!Directory.GetFiles(Path.Combine(root, "phone")).Any(f => Path.GetFileName(f) == keys.Keyed("file\n" + doc.File)), "et l'autre appareil");
    }
    finally { try { Directory.Delete(root, true); } catch (IOException) { } }
});

await Scenario("Reservations par mail : le hub ajoute l'evenement et le billet, chaque appareil les recoit", async lab =>
{
    var booking = new Booking("k1", "Train Paris Montparnasse → Nantes (TGV 8823)", Bookings.Voyage, new DateTime(2026, 12, 5), null, 8, 12,
        "Paris Montparnasse", "Réservation QWERTY. Ajouté depuis un mail reçu le 30 novembre 2026.");
    var pushed = lab.PushAsHub(MailWorker.Rows(booking, [("Billet QWERTY", new string('a', 64), 1234)]));
    Check(pushed.Results.All(r => r.Status != MutationStatus.Conflict), "le catalogue accepte l'evenement, le fichier et le billet");

    var db = Path.Combine(Path.GetTempPath(), "akashic-mail-" + Guid.NewGuid().ToString("N") + ".db");
    try
    {
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db))
        {
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE CalendarEvent (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Kind INTEGER NOT NULL, Date TEXT NOT NULL, EndDate TEXT,
                    StartHour INTEGER, StartMinute INTEGER, RecurringYearly INTEGER NOT NULL DEFAULT 0, Location TEXT NOT NULL DEFAULT '', Notes TEXT NOT NULL DEFAULT '', CreatedAt TEXT NOT NULL);
                CREATE TABLE Ticket (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, FilePath TEXT NOT NULL, MimeType TEXT NOT NULL, Date TEXT NOT NULL,
                    EventId INTEGER, EventTitle TEXT NOT NULL, CreatedAt TEXT NOT NULL, Hour INTEGER, Minute INTEGER);
                """;
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var hub = new HubClient(lab.Address.ToString(), await lab.TokenAsync("phone-mail"));
        var tables = AkashicCatalog.Tables.Where(t => t.EntityType is "CalendarEvent" or "Ticket").Append(FileSync.IndexTable).ToList();
        await new SyncEngine(db, hub, tables).RunAsync();
        using var r = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db);
        r.Open();
        var q = r.CreateCommand();
        q.CommandText = "SELECT e.Title, e.Kind, substr(e.Date,1,10), e.StartHour, e.StartMinute, e.Location, t.Title, t.FilePath, t.Date, t.EventTitle FROM Ticket t JOIN CalendarEvent e ON e.Id = t.EventId";
        using var row = q.ExecuteReader();
        Check(row.Read() && row.GetString(0) == booking.Title && row.GetInt64(1) == Bookings.Voyage && row.GetString(2) == "2026-12-05" && row.GetInt64(3) == 8
            && row.GetInt64(4) == 12 && row.GetString(5) == "Paris Montparnasse" && row.GetString(6) == "Billet QWERTY" && row.GetString(7).StartsWith(@"media\tickets\")
            && row.GetString(8) == "2026-12-05" && row.GetString(9) == booking.Title,
            "l'appareil a l'evenement (Voyage, 5 decembre 8h12) et le billet relie a lui");
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { File.Delete(db); } catch (IOException) { } }
});

await Scenario("21. Avis de synchro : les deux appareils savent (conflit, element garde, envoi en attente)", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Houmous", "Taboule", "Falafels");
    SyncTable[] withNotices = [.. Lab.Tables, new("SyncNotice", "SyncNotice")];
    foreach (var d in new[] { pc, phone }) { d.Sql(SyncNotices.CreateSql); d.UseCatalogue(withNotices); }
    async Task<SyncReport> SyncAndPublish(Device d)
    {
        var r = await d.Sync();
        if (SyncNotices.Publish(d.DbPath, d.Name, r.Revived) > 0) await d.Sync();
        return r;
    }

    // Edit beats delete: deleted on the PC, edited on the phone.
    pc.DeleteByTitle("Taboule");
    phone.Edit("Taboule", notes: "menthe fraiche");
    await pc.Sync();
    var r = await SyncAndPublish(phone);
    Check(r.Revived.Count == 1 && !r.Revived[0].DeletedHere && r.Revived[0].Label == "Taboule" && r.Revived[0].Device == pc.Name,
        "le telephone sait que sa recette modifiee a ete gardee malgre la suppression du PC");
    await pc.Sync();
    var onPc = SyncNotices.List(pc.DbPath).SingleOrDefault(n => n.Kind == "revived");
    Check(pc.Get("Taboule")?.Notes == "menthe fraiche" && onPc is not null, "le PC recupere la recette ET l'avis");
    var names = new Dictionary<string, string> { [phone.Name] = "Téléphone" };
    Check(onPc is not null && SyncNotices.RevivedLine(onPc, d => SyncNotices.DeviceName(d, pc.Name, "ce PC", names))
            == "Recette « Taboule » supprimée sur ce PC mais modifiée sur Téléphone : gardée.",
        "la phrase dit qui a supprime et qui a modifie");
    Check(SyncNotices.IsFeminine("LearnCard") && !SyncNotices.IsFeminine("LearnWord"), "« Carte de révision … supprimée », « Mot … supprimé »");

    // A conflict on one field: the phone keeps its text, the PC (whose version lost) is told too.
    pc.Edit("Houmous", notes: "citron");
    phone.Edit("Houmous", notes: "cumin");
    await pc.Sync();
    await SyncAndPublish(phone);
    await pc.Sync();
    var conflict = SyncNotices.List(pc.DbPath).SingleOrDefault(n => n.Kind == "conflict");
    Check(conflict is { KeptValue: "cumin", LostValue: "citron" } && conflict.KeptDevice == phone.Name && conflict.LostDevice == pc.Name,
        "le PC liste le conflit : gardee (telephone) et mise de cote (ce PC), cote a cote");
    Check(SyncEngine.Conflicts(phone.DbPath).Count == 0, "plus rien dans sync_conflict : tout est passe dans les avis");

    // « Utiliser celle-ci » on the PC: a normal edit that reaches the phone; the notice swaps.
    Check(conflict is not null && SyncNotices.CanUse(conflict) && SyncNotices.Use(pc.DbPath, conflict, pc.Name), "« Utiliser celle-ci » sur le PC");
    Check(SyncEngine.PendingCount(pc.DbPath, withNotices) == 2, "2 changements a envoyer (la recette et l'avis)");
    await pc.Sync(); await phone.Sync();
    Check(phone.Get("Houmous")?.Notes == "citron" && pc.Get("Houmous")?.Notes == "citron", "la version choisie arrive sur le telephone");
    Check(SyncNotices.List(phone.DbPath).Single(n => n.Kind == "conflict") is { KeptValue: "citron", LostValue: "cumin" } c2 && c2.KeptDevice == pc.Name && c2.LostDevice == phone.Name, "l'avis montre les versions inversees partout, chacune sous son appareil");
    Check(SyncEngine.PendingCount(pc.DbPath, withNotices) == 0, "plus rien a envoyer");

    // « Lu, effacer » on one device clears it on the other.
    SyncNotices.Dismiss(phone.DbPath, SyncNotices.List(phone.DbPath).Single(n => n.Kind == "revived").Id);
    await phone.Sync(); await pc.Sync();
    Check(SyncNotices.List(pc.DbPath).All(n => n.Kind != "revived"), "« Lu, effacer » sur le telephone efface l'avis du PC");

    // Back after a long time: the push waits when changes met changes made elsewhere.
    pc.Edit("Falafels", notes: "pois chiches trempes");
    phone.Edit("Falafels", notes: "feves");
    await pc.Sync();
    phone.Engine.ConfirmPush = rep => rep.Conflicts == 0;
    var held = await phone.Sync();
    phone.Engine.ConfirmPush = null;
    Check(held.PushHeld && held.Pushed == 0 && held.Conflicts == 1, "l'envoi attend : 1 changement touche un element modifie depuis, rien n'est parti");
    Check(SyncEngine.PendingCount(phone.DbPath, withNotices) >= 1 && pc.Get("Falafels")?.Notes == "pois chiches trempes", "le PC n'a rien recu, le telephone compte ce qui attend");
    await SyncAndPublish(phone); await pc.Sync();
    Check(pc.Get("Falafels")?.Notes == "feves", "« Envoyer quand meme » : la version du telephone part");

    // Device names from the hub, and a rename.
    Check(await pc.Hub.RenameDeviceAsync("Bureau"), "le PC se renomme sur le hub");
    var known = await phone.Hub.DeviceNamesAsync();
    Check(known.TryGetValue(pc.Name, out var pcName) && pcName == "Bureau", "le telephone connait le nom du PC");

    // A row refused here, said in plain words.
    var failure = new SyncFailure(1, "ProjectTask", "t1", """{"ProjectId":"gone","Text":"Appeler le menuisier"}""", pc.Name, "SQLite Error 19: 'FOREIGN KEY constraint failed'.", "2026-12-03 10:00:00");
    phone.Sql("INSERT INTO sync_map(entity_type, sync_id, local_id, rev, deleted) VALUES ('PersonalProject', 'gone', NULL, 3, 1)");
    var said = SyncNotices.Describe(phone.DbPath, failure);
    Check(said == "Tâche de projet « Appeler le menuisier » : le changement venu d'un autre appareil n'a pas pu être appliqué ici, car l'élément auquel il se rattache (projet personnel) a été supprimé ici.",
        $"ligne refusee en mots simples [{said}]");
});

await Scenario("21b. Avis de conflit sur un poeme : « Utiliser celle-ci » rend le texte ET sa mise en forme", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    SyncTable[] tables = [.. Lab.Tables, .. AkashicCatalog.Tables.Where(t => t.EntityType is "Recueil" or "Poem"), new("SyncNotice", "SyncNotice")];
    foreach (var d in new[] { pc, phone })
    {
        d.Sql(SyncNotices.CreateSql);
        d.Sql("CREATE TABLE Recueil (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL, Summary TEXT NOT NULL DEFAULT '')");
        d.Sql("""
            CREATE TABLE Poem (Id INTEGER PRIMARY KEY AUTOINCREMENT, RecueilId INTEGER REFERENCES Recueil(Id) ON DELETE SET NULL,
                Title TEXT NOT NULL, Text TEXT NOT NULL DEFAULT '', CreatedAt TEXT NOT NULL, RichContent TEXT NOT NULL DEFAULT '')
            """);
        d.UseCatalogue(tables);
    }
    async Task SyncAndPublish(Device d)
    {
        var r = await d.Sync();
        if (SyncNotices.Publish(d.DbPath, d.Name, r.Revived) > 0) await d.Sync();
    }
    string? Poem(Device d, string column) => d.Text($"SELECT {column} FROM Poem WHERE Title = 'Vent'");
    pc.Sql("INSERT INTO Poem (Title, Text, CreatedAt, RichContent) VALUES ('Vent', 'Le vent', '2026-12-01T10:00:00', '<FlowDocument>Le vent</FlowDocument>')");
    await pc.Sync(); await phone.Sync();
    Check(Poem(phone, "RichContent") == "<FlowDocument>Le vent</FlowDocument>", "le poeme et sa mise en forme arrivent sur le telephone");

    pc.Sql("UPDATE Poem SET Text = 'Le vent du PC', RichContent = '<FlowDocument><Bold>Le vent du PC</Bold></FlowDocument>'");
    phone.Sql("UPDATE Poem SET Text = 'Le vent du telephone', RichContent = '<FlowDocument><Italic>Le vent du telephone</Italic></FlowDocument>'");
    await pc.Sync();
    await SyncAndPublish(phone);
    await pc.Sync();
    var n = SyncNotices.List(pc.DbPath).SingleOrDefault();
    Check(n is { Kind: SyncNotices.GroupKind, Field: "Text" } && SyncNotices.Shown(n.KeptValue) == "Le vent du telephone" && SyncNotices.Shown(n.LostValue) == "Le vent du PC",
        $"un seul avis pour le poeme : les cartes montrent les deux textes en clair [{n?.Kind} {n?.Field}]");
    Check(n is not null && SyncNotices.CanUse(n) && SyncNotices.Use(pc.DbPath, n, pc.Name), "« Utiliser celle-ci » sur le PC");
    Check(Poem(pc, "Text") == "Le vent du PC" && Poem(pc, "RichContent") == "<FlowDocument><Bold>Le vent du PC</Bold></FlowDocument>",
        "la version choisie revient avec son gras (texte et mise en forme)");
    await pc.Sync(); await phone.Sync();
    Check(Poem(phone, "Text") == "Le vent du PC" && Poem(phone, "RichContent") == "<FlowDocument><Bold>Le vent du PC</Bold></FlowDocument>",
        "et arrive ainsi sur le telephone");
    var back = SyncNotices.List(phone.DbPath).Single();
    Check(SyncNotices.Shown(back.KeptValue) == "Le vent du PC" && SyncNotices.CanUse(back) && SyncNotices.Use(phone.DbPath, back, phone.Name)
          && Poem(phone, "RichContent") == "<FlowDocument><Italic>Le vent du telephone</Italic></FlowDocument>",
        "l'avis inverse permet de revenir a l'autre version, italique comprise");

    // A notice written by an older version: only the plain text. Same as before: the text comes back, the formatting is emptied.
    var syncId = pc.Text("SELECT sync_id FROM sync_map WHERE entity_type = 'Poem'");
    pc.Sql($"INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptValue, LostValue, KeptDevice, LostDevice, CreatedAt) VALUES ('conflict', 'Poem', '{syncId}', 'Vent', 'Text', 'x', 'Ancien texte', 'a', 'b', '2026-12-01 10:00:00')");
    var old = SyncNotices.List(pc.DbPath).Single(x => x.Kind == "conflict");
    Check(SyncNotices.Shown(old.LostValue) == "Ancien texte" && SyncNotices.CanUse(old) && SyncNotices.Use(pc.DbPath, old, pc.Name)
          && Poem(pc, "Text") == "Ancien texte" && Poem(pc, "RichContent") == "",
        "un ancien avis (texte seul) marche comme avant");
    Check(SyncNotices.Unpack("pas de groupe", ["Text", "RichContent"]) is null && SyncNotices.Shown("texte\n{pas un groupe}") == "texte\n{pas un groupe}",
        "un texte ordinaire n'est jamais pris pour un groupe");
});

await Scenario("21c. Meme champ modifie sur deux appareils : la modification la plus recente gagne", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Houmous", "Taboule", "Falafels");
    SyncTable[] withNotices = [.. Lab.Tables, new("SyncNotice", "SyncNotice")];
    foreach (var d in new[] { pc, phone }) { d.Sql(SyncNotices.CreateSql); d.UseCatalogue(withNotices); }
    async Task SyncAndPublish(Device d)
    {
        var r = await d.Sync();
        if (SyncNotices.Publish(d.DbPath, d.Name, r.Revived) > 0) await d.Sync();
    }
    var t0 = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);

    // The phone edits first, offline (its 30 s count dates the edit); the PC edits later and syncs first.
    phone.Clock = t0; phone.Edit("Houmous", notes: "cumin (telephone, 10:00)"); phone.Stamp();
    pc.Clock = t0.AddMinutes(5); pc.Edit("Houmous", notes: "citron (PC, 10:05)"); await pc.Sync();
    phone.Clock = t0.AddMinutes(30);
    await SyncAndPublish(phone); await pc.Sync();
    Check(phone.Get("Houmous")?.Notes == "citron (PC, 10:05)" && pc.Get("Houmous")?.Notes == "citron (PC, 10:05)",
        "le telephone synchronise en dernier mais sa modification est plus ancienne : celle du PC reste partout");
    var n = SyncNotices.List(pc.DbPath).SingleOrDefault(x => x.Kind == "conflict");
    Check(n is { KeptValue: "citron (PC, 10:05)", LostValue: "cumin (telephone, 10:00)" } && n.KeptDevice == pc.Name && n.LostDevice == phone.Name,
        $"la carte montre gardee (PC) et mise de cote (telephone), chacune sous son appareil [{n?.KeptDevice} / {n?.LostDevice}]");
    Check(n is not null && SyncNotices.CanUse(n), "« Utiliser celle-ci » reste possible : rien n'est perdu");

    // The newer edit is the one synced last: it wins, as before.
    pc.Clock = t0.AddHours(1); pc.Edit("Taboule", notes: "persil (PC, 11:00)"); await pc.Sync();
    phone.Clock = t0.AddHours(1).AddMinutes(5); phone.Edit("Taboule", notes: "menthe (telephone, 11:05)");
    await SyncAndPublish(phone); await pc.Sync();
    Check(phone.Get("Taboule")?.Notes == "menthe (telephone, 11:05)" && pc.Get("Taboule")?.Notes == "menthe (telephone, 11:05)",
        "la modification la plus recente, synchronisee en dernier, gagne aussi");
    var n2 = SyncNotices.List(pc.DbPath).SingleOrDefault(x => x.Kind == "conflict" && x.Label == "Taboule");
    Check(n2 is { LostValue: "persil (PC, 11:00)" } && n2.KeptDevice == phone.Name && n2.LostDevice == pc.Name, "la version du PC est mise de cote, sous son nom");

    // A version without an edit time (an older app): the rule of before, the device syncing last keeps its own.
    pc.Clock = t0.AddHours(2).AddMinutes(10); pc.Edit("Falafels", notes: "feves (ancienne app)"); pc.Stamp();
    pc.Sql("UPDATE sync_map SET edited_at = NULL WHERE entity_type = 'Recipe'");
    await pc.Sync();
    phone.Clock = t0.AddHours(2); phone.Edit("Falafels", notes: "pois chiches (telephone)");
    await SyncAndPublish(phone); await pc.Sync();
    Check(pc.Get("Falafels")?.Notes == "pois chiches (telephone)", "sans heure de modification d'un cote : comme avant, le dernier a synchroniser garde la sienne");
});

await Scenario("22. Meme seconde, deux choses differentes : jamais fusionnees", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    // The lab gives every recipe the same CreatedAt: two devices not linked yet, each with its own recipe.
    pc.Add("Gaspacho"); pc.Add("Houmous");
    phone.Add("Veloute de potimarron"); phone.Add("Houmous");
    await pc.Sync(); var r = await phone.Sync(); await pc.Sync();
    Check(r.Adopted == 1, $"seul « Houmous » (meme titre) est reconnu comme le meme [{r}]");
    Check(pc.Count() == 3 && phone.Count() == 3 && lab.HubRows() == 3, "3 recettes partout : le gaspacho et le veloute restent deux recettes");
    Check(pc.Get("Veloute de potimarron") is not null && phone.Get("Gaspacho") is not null, "chacun a recu la recette de l'autre");
});

await Scenario("23. Albums : ranger, ressortir, supprimer avec ses photos (corbeille)", async lab =>
{
    // SchemaInitializer / Room v15: PhotoAlbum.HiddenAt (« Ranger l'album ») and PhotoAlbum.DeletedAt (the bin). The PC's
    // writes are those of PhotoAlbumRepository.SetHidden / AkashicBin.Put / Restore, the phone's those of its PhotoAlbums.kt
    // and data/AkashicBin.kt; an app from before v15 has neither column.
    var tables = Lab.Tables.Where(t => t.EntityType is "Recipe" or "JournalEntry")
        .Concat(AkashicCatalog.Tables.Where(t => t.EntityType is "PhotoAlbum" or "Photo"))
        .Append(FileSync.IndexTable).ToList();
    const string photo = "CREATE TABLE Photo (Id INTEGER PRIMARY KEY AUTOINCREMENT, ImagePath TEXT NOT NULL, Title TEXT NOT NULL DEFAULT '', Description TEXT NOT NULL DEFAULT '', " +
                         "TakenDate TEXT, Tags TEXT NOT NULL DEFAULT '', IsFavorite INTEGER NOT NULL DEFAULT 0, AlbumId INTEGER, ImportedAt TEXT NOT NULL, VersionOfId INTEGER, DeletedAt TEXT);";
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var old = await lab.Device("ancien");
    pc.Sql("DROP TABLE Photo; CREATE TABLE PhotoAlbum (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT, HiddenAt TEXT);" +
           photo.Replace("AlbumId INTEGER", "AlbumId INTEGER REFERENCES PhotoAlbum(Id) ON DELETE SET NULL"));
    phone.Sql("DROP TABLE Photo; CREATE TABLE PhotoAlbum (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT, HiddenAt TEXT);" + photo);
    old.Sql("DROP TABLE Photo; CREATE TABLE PhotoAlbum (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL);" + photo);
    foreach (var d in new[] { pc, phone, old }) d.UseCatalogue(tables);

    pc.Sql("INSERT INTO PhotoAlbum (Name, CreatedAt) VALUES ('Atelier', '2026-12-03T09:00:00'), ('Vacances', '2026-12-03T09:00:01');" +
           @"INSERT INTO Photo (ImagePath, Title, AlbumId, ImportedAt) VALUES ('media\archive\a1.jpg', 'a1', 1, '2026-12-03T09:10:00'), ('media\archive\a2.jpg', 'a2', 1, '2026-12-03T09:10:01'), ('media\archive\v1.jpg', 'v1', 2, '2026-12-03T09:10:02')");
    await pc.Sync(); await phone.Sync(); await old.Sync();
    Check(phone.Long("SELECT COUNT(*) FROM PhotoAlbum") == 2 && phone.Long("SELECT COUNT(*) FROM Photo") == 3, "(depart : les 2 albums et leurs 3 photos sont sur le telephone)");

    // ---- Put away on the PC: put away on the phone; the old app gets the album as before.
    pc.Sql("UPDATE PhotoAlbum SET HiddenAt = '2026-12-03T10:00:00' WHERE Name = 'Atelier'");
    await pc.Sync(); await phone.Sync(); await old.Sync();
    Check(phone.Text("SELECT HiddenAt FROM PhotoAlbum WHERE Name = 'Atelier'") == "2026-12-03T10:00:00" && phone.Text("SELECT HiddenAt FROM PhotoAlbum WHERE Name = 'Vacances'") is null,
        "range sur le PC -> range sur le telephone (seul cet album)");
    Check(phone.Long("SELECT COUNT(*) FROM Photo p JOIN PhotoAlbum a ON a.Id = p.AlbumId WHERE a.Name = 'Atelier'") == 2, "ses photos restent dans l'album");
    Check(old.Long("SELECT COUNT(*) FROM PhotoAlbum") == 2 && old.Long("SELECT COUNT(*) FROM sync_failed") == 0, "une app d'avant la colonne recoit l'album sans erreur");

    // ---- « Ressortir » on the phone: back in view on the PC. Put away again on the phone, edited by the old app meanwhile: stays put away.
    phone.Sql("UPDATE PhotoAlbum SET HiddenAt = NULL WHERE Name = 'Atelier'");
    await phone.Sync(); await pc.Sync();
    Check(pc.Text("SELECT HiddenAt FROM PhotoAlbum WHERE Name = 'Atelier'") is null, "ressorti sur le telephone -> de retour sur le PC");
    phone.Sql("UPDATE PhotoAlbum SET HiddenAt = '2026-12-03T10:30:00' WHERE Name = 'Atelier'");
    await phone.Sync(); await pc.Sync(); await old.Sync();
    old.Sql("UPDATE PhotoAlbum SET Name = 'Atelier 2026' WHERE Name = 'Atelier'");
    await old.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Text("SELECT HiddenAt FROM PhotoAlbum WHERE Name = 'Atelier 2026'") == "2026-12-03T10:30:00" && phone.Text("SELECT HiddenAt FROM PhotoAlbum WHERE Name = 'Atelier 2026'") == "2026-12-03T10:30:00",
        "renomme par l'ancienne app : le nom passe, l'album reste range (la colonne qu'elle ignore n'est pas effacee)");

    // ---- Deleted on the phone (album and its photos, one stamp): in the PC's bin, files and rows still there.
    phone.Sql("UPDATE Photo SET DeletedAt = '2026-12-03T11:00:00' WHERE AlbumId = (SELECT Id FROM PhotoAlbum WHERE Name = 'Atelier 2026') AND DeletedAt IS NULL;" +
              "UPDATE PhotoAlbum SET DeletedAt = '2026-12-03T11:00:00' WHERE Name = 'Atelier 2026'");
    var r = await phone.Sync();
    Check(r.PushedDeletes == 0 && r.Pushed == 3, $"supprimer l'album envoie 3 modifications (l'album, ses 2 photos), aucune suppression [{r}]");
    await pc.Sync();
    Check(pc.Text("SELECT DeletedAt FROM PhotoAlbum WHERE Name = 'Atelier 2026'") == "2026-12-03T11:00:00"
          && pc.Long("SELECT COUNT(*) FROM Photo WHERE DeletedAt = '2026-12-03T11:00:00' AND AlbumId = (SELECT Id FROM PhotoAlbum WHERE Name = 'Atelier 2026')") == 2
          && pc.Long("SELECT COUNT(*) FROM Photo WHERE DeletedAt IS NULL") == 1,
        "supprime sur le telephone -> l'album et ses 2 photos dans la corbeille du PC, l'autre album intact");

    // ---- Restored on the PC (AkashicBin.Restore: the album, then the photos of its stamp): back on the phone.
    pc.Sql("UPDATE Photo SET DeletedAt = NULL WHERE AlbumId = (SELECT Id FROM PhotoAlbum WHERE Name = 'Atelier 2026') AND DeletedAt = (SELECT DeletedAt FROM PhotoAlbum WHERE Name = 'Atelier 2026');" +
           "UPDATE PhotoAlbum SET DeletedAt = NULL WHERE Name = 'Atelier 2026'");
    await pc.Sync(); await phone.Sync();
    Check(phone.Text("SELECT DeletedAt FROM PhotoAlbum WHERE Name = 'Atelier 2026'") is null && phone.Long("SELECT COUNT(*) FROM Photo WHERE DeletedAt IS NULL") == 3,
        "restaure sur le PC -> l'album et ses photos de retour sur le telephone");

    // ---- Deleted on the PC, removed for good on the phone (purge: the photos, then the album): gone everywhere.
    pc.Sql("UPDATE Photo SET DeletedAt = '2026-12-03T12:00:00' WHERE AlbumId = (SELECT Id FROM PhotoAlbum WHERE Name = 'Vacances');" +
           "UPDATE PhotoAlbum SET DeletedAt = '2026-12-03T12:00:00' WHERE Name = 'Vacances'");
    await pc.Sync(); await phone.Sync();
    Check(phone.Text("SELECT DeletedAt FROM PhotoAlbum WHERE Name = 'Vacances'") == "2026-12-03T12:00:00" && phone.Long("SELECT COUNT(*) FROM Photo WHERE DeletedAt IS NOT NULL") == 1,
        "supprime sur le PC -> dans la corbeille du telephone, avec sa photo");
    phone.Sql("DELETE FROM Photo WHERE AlbumId = (SELECT Id FROM PhotoAlbum WHERE Name = 'Vacances') AND DeletedAt IS NOT NULL; DELETE FROM PhotoAlbum WHERE Name = 'Vacances'");
    r = await phone.Sync();
    await pc.Sync(); await old.Sync();
    Check(r.PushedDeletes == 2 && pc.Long("SELECT COUNT(*) FROM PhotoAlbum WHERE Name = 'Vacances'") == 0 && pc.Long("SELECT COUNT(*) FROM Photo WHERE Title = 'v1'") == 0
          && old.Long("SELECT COUNT(*) FROM PhotoAlbum WHERE Name = 'Vacances'") == 0, $"retire pour de bon : parti de partout, avec sa photo [{r}]");
    var quiet = new[] { await pc.Sync(), await phone.Sync(), await old.Sync(), await pc.Sync() };
    Check(quiet.All(x => x.NothingToDo) && pc.Long("SELECT COUNT(*) FROM sync_failed") + phone.Long("SELECT COUNT(*) FROM sync_failed") + old.Long("SELECT COUNT(*) FROM sync_failed") == 0,
        "plus rien a echanger, aucune ligne refusee");
});

await Scenario("23b. Etapes d'un projet : le lien voyage, une ancienne appli ne le perd pas", async lab =>
{
    var tables = AkashicCatalog.Tables.Where(t => t.EntityType is "PersonalProject" or "ProjectTask").ToList();
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    var old = await lab.Device("ancien"); // an app from before the columns
    foreach (var d in new[] { pc, phone, old })
    {
        d.Sql("CREATE TABLE PersonalProject (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT);" +
              "CREATE TABLE ProjectTask (Id INTEGER PRIMARY KEY AUTOINCREMENT, ProjectId INTEGER NOT NULL, Text TEXT NOT NULL, IsDone INTEGER NOT NULL DEFAULT 0, DeletedAt TEXT);");
        if (d != old) d.Sql("ALTER TABLE ProjectTask ADD COLUMN IsStage INTEGER NOT NULL DEFAULT 0; ALTER TABLE ProjectTask ADD COLUMN StageId INTEGER; ALTER TABLE ProjectTask ADD COLUMN DoneAt TEXT;");
        d.UseCatalogue(tables);
    }
    phone.Sql("INSERT INTO PersonalProject (Name, CreatedAt) VALUES ('A part', '2026-12-04T10:00:00'); INSERT INTO ProjectTask (ProjectId, Text) VALUES (1, 'autre')"); // other row ids than the PC's
    pc.Sql("INSERT INTO PersonalProject (Name, CreatedAt) VALUES ('Bateau', '2026-12-05T10:00:00');" +
           "INSERT INTO ProjectTask (ProjectId, Text, IsStage) VALUES (1, 'Jouer a deux', 1); INSERT INTO ProjectTask (ProjectId, Text, StageId) VALUES (1, 'Tourner ensemble', 1)");
    foreach (var d in new[] { pc, phone, old, pc, phone }) await d.Sync();
    const string linked = "SELECT COUNT(*) FROM ProjectTask t JOIN ProjectTask s ON s.Id = t.StageId WHERE t.Text = 'Tourner ensemble' AND s.Text = 'Jouer a deux' AND s.IsStage = 1";
    Check(phone.Long(linked) == 1 && phone.Long("SELECT StageId FROM ProjectTask WHERE Text = 'Tourner ensemble'") != 1, "la tache arrive dans son etape, sous les numeros du telephone");
    old.Sql("UPDATE ProjectTask SET IsDone = 1 WHERE Text = 'Tourner ensemble'");
    foreach (var d in new[] { old, pc, phone }) await d.Sync();
    Check(pc.Long(linked + " AND t.IsDone = 1") == 1 && phone.Long(linked + " AND t.IsDone = 1") == 1, "cochee sur une ancienne appli : elle reste dans son etape");
});

await Scenario("24. Corbeille et doublons : un nouveau jour ne disparait pas, deux taches pareilles restent deux", async lab =>
{
    var tables = Lab.Tables.Where(t => t.EntityType is "Recipe" or "JournalEntry")
        .Concat(AkashicCatalog.Tables.Where(t => t.EntityType is "PersonalProject" or "ProjectTask")).ToList();
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    foreach (var d in new[] { pc, phone })
    {
        d.Sql("ALTER TABLE JournalEntry ADD COLUMN DeletedAt TEXT;" +
              "CREATE TABLE PersonalProject (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT);" +
              "CREATE TABLE ProjectTask (Id INTEGER PRIMARY KEY AUTOINCREMENT, ProjectId INTEGER NOT NULL, Text TEXT NOT NULL, IsDone INTEGER NOT NULL DEFAULT 0, DeletedAt TEXT);");
        d.UseCatalogue(tables);
    }

    // ---- The entry of a day in the bin on both, then a new entry for that day on the phone: a row of its own on the PC.
    pc.WriteDay("2026-12-03", "texte d'origine");
    await pc.Sync(); await phone.Sync();
    pc.Sql("UPDATE JournalEntry SET DeletedAt = '2026-12-04T09:00:00' WHERE substr(EntryDate, 1, 10) = '2026-12-03'");
    await pc.Sync(); await phone.Sync();
    phone.WriteDay("2026-12-03", "nouveau texte", time: "T08:30:00.0000000");
    await phone.Sync(); await pc.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM JournalEntry WHERE DeletedAt IS NULL AND Text = 'nouveau texte'") == 1
          && pc.Long("SELECT COUNT(*) FROM JournalEntry WHERE DeletedAt IS NOT NULL AND Text = 'texte d''origine'") == 1,
        "nouvelle entree pour un jour dont l'entree est a la corbeille : visible sur le PC, l'ancienne reste a la corbeille");

    // ---- Two tasks with the same text in one project, written on the phone: two on the PC.
    phone.Sql("INSERT INTO PersonalProject (Name, CreatedAt) VALUES ('Cuisine', '2026-12-04T10:00:00')");
    await phone.Sync(); await pc.Sync();
    phone.Sql("INSERT INTO ProjectTask (ProjectId, Text) VALUES (1, 'acheter du tahini')");
    await phone.Sync(); await pc.Sync();
    phone.Sql("INSERT INTO ProjectTask (ProjectId, Text) VALUES (1, 'acheter du tahini')");
    await phone.Sync(); await pc.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM ProjectTask WHERE Text = 'acheter du tahini'") == 2, "deux taches au meme texte sur le telephone -> deux sur le PC");

    var quiet = new[] { await pc.Sync(), await phone.Sync() };
    Check(quiet.All(x => x.NothingToDo) && pc.Long("SELECT COUNT(*) FROM sync_failed") + phone.Long("SELECT COUNT(*) FROM sync_failed") == 0,
        "plus rien a echanger, aucune ligne refusee");
});

// 25. The server is lost and put back from last night's backup while the PC and the phone survive
// (GUIDE-REPRISE.md §6). The restored journal hands out sequence numbers the devices have already read past, so
// "the hub is behind me" alone cannot tell: once one device has sent its rows again, the hub's head passes the other
// device's cursor and that device would carry on, skipping rows and never sending back what the backup missed.
// The journal's id, renewed by every restore, tells each device to start over on its own.
await Scenario("25. Serveur remis depuis la sauvegarde, PC et telephone intacts", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Houmous", "Taboule", "Falafels");
    var backup = lab.BackupHub();

    // After the backup: the phone adds and edits, the PC receives part of it, then the server dies.
    phone.Add("Moutabal");
    phone.Edit("Houmous", "plus de tahini");
    await phone.Sync(); await pc.Sync();
    phone.Add("Fattouche");                       // the PC never sees it before the crash
    phone.Edit("Taboule", "persil plat");
    await phone.Sync();
    pc.Add("Mjadara");
    await pc.Sync();

    await lab.RestoreHubAsync(backup);

    // The PC is the first to reach the restored server, and has a lot to say (a whole evening of new recipes).
    for (var i = 1; i <= 15; i++) pc.Add($"Mezze {i}");
    var stopped = false;
    try { await pc.Sync(); }
    catch (SyncSafetyException) { stopped = true; SyncEngine.ResetForHub(pc.DbPath); await pc.Sync(); } // the manual way
    Check(!stopped, "le PC repart seul sur le serveur remis (pas d'arret, pas de « Reinitialiser » a faire)");

    // The phone comes back after the hub's head has gone past its cursor.
    await phone.Sync(); await pc.Sync(); await phone.Sync();
    var expected = new[] { "Falafels", "Fattouche", "Houmous", "Mjadara", "Moutabal", "Taboule" }.Concat(Enumerable.Range(1, 15).Select(i => $"Mezze {i}")).Order(StringComparer.Ordinal).ToList();
    Check(pc.Titles().Order(StringComparer.Ordinal).SequenceEqual(expected), $"le PC a tout, y compris ce que seul le telephone avait ({pc.Count()} recettes)");
    Check(phone.Titles().Order(StringComparer.Ordinal).SequenceEqual(expected), $"le telephone a tout, y compris ce que le PC a envoye au serveur remis ({phone.Count()} recettes)");
    Check(pc.Field("Houmous", "Notes") == "plus de tahini" && pc.Field("Taboule", "Notes") == "persil plat" && phone.Field("Taboule", "Notes") == "persil plat",
        "les modifications faites apres la sauvegarde reviennent partout");
    Check(SyncEngine.WireDump(pc.DbPath, Lab.Tables).SequenceEqual(SyncEngine.WireDump(phone.DbPath, Lab.Tables)), "PC et telephone identiques, ligne a ligne");
    var quiet = new[] { await pc.Sync(), await phone.Sync() };
    Check(quiet.All(x => x.NothingToDo), "puis plus rien a echanger");

    // A device that joins later gets the same content, once.
    var tablet = await lab.Device("tablette");
    await tablet.Sync();
    Check(tablet.Count() == expected.Count, $"un nouvel appareil recoit tout, sans doublon ({tablet.Count()} recettes)");
});

// 26. A column added by an update of the app (TransitionStep.DoneAt, 9 December 2026). The device updated first fills
// it; the other one, still on the old version, edits the row (its version lacks the key: the hub keeps the value), then
// gets the update: its new, empty column is not an edit and must not be sent over the value, it is filled from the hub.
await Scenario("26. Une colonne ajoutee par une mise a jour n'efface jamais la valeur de l'autre appareil", async lab =>
{
    var pc = await lab.Device("pc");
    var old = await lab.Device("vieux-telephone", withoutServings: true);
    pc.Add("Falafels"); pc.Add("Houmous"); pc.Add("Taboule");
    await pc.Sync(); await old.Sync();
    pc.Set("Falafels", "Servings", "4"); pc.Set("Houmous", "Servings", "6"); pc.Set("Taboule", "Servings", "2");
    await pc.Sync(); await old.Sync();

    // Still old: it edits Houmous (its payload has no Servings key).
    old.Edit("Houmous", "plus de citron");
    await old.Sync();
    var witness = await lab.Device("temoin");
    await witness.Sync();
    Check(witness.Get("Houmous") is { Servings: 6, Notes: "plus de citron" }, "un appareil ancien modifie la ligne : le serveur garde la valeur de la colonne qu'il ne connait pas");

    // Updated: Falafels untouched, Taboule edited while the update was installed (before any sync).
    old.UpgradeServings();
    old.Edit("Taboule", "persil plat");
    Check(old.Stamp() == 1, $"apres la mise a jour, seule la vraie modification compte comme a envoyer ({old.Stamp()})");
    var r = await old.Sync();
    await pc.Sync(); await witness.Sync();
    Check(pc.Get("Falafels")?.Servings == 4 && pc.Get("Houmous")?.Servings == 6 && pc.Get("Taboule")?.Servings == 2, $"le PC garde ses valeurs [{r}]");
    Check(old.Get("Falafels")?.Servings == 4 && old.Get("Houmous")?.Servings == 6 && old.Get("Taboule")?.Servings == 2, "l'appareil mis a jour recoit les valeurs du serveur");
    Check(pc.Get("Taboule")?.Notes == "persil plat" && witness.Get("Taboule") is { Servings: 2, Notes: "persil plat" }, "sa modification faite pendant la mise a jour arrive, sans effacer la valeur");
    Check(r.Pushed == 1, $"seule la ligne vraiment modifiee est envoyee ({r.Pushed})");
    var quiet = new[] { await old.Sync(), await pc.Sync() };
    Check(quiet.All(x => x.NothingToDo) && pc.Dump() == old.Dump(), "puis plus rien a echanger, memes contenus");

    // A later value set on the updated device travels as usual.
    old.Set("Falafels", "Servings", "8");
    await old.Sync(); await pc.Sync();
    Check(pc.Get("Falafels")?.Servings == 8, "une valeur mise ensuite sur l'appareil mis a jour arrive normalement");
});

// 27. One bad file (locked by another program while the sync runs) used to stop the PC's whole run: the other files, the
// rows, and the « last success » that keeps the PC from believing it was away.
await Scenario("27. Un fichier verrouille n'arrete ni les autres fichiers ni les lignes", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    pc.AddPhoto("media/photos/a.jpg", [1, 2, 3], "a");
    pc.AddPhoto("media/photos/b.jpg", [4, 5, 6], "b");
    pc.Add("Houmous");
    using (new FileStream(Path.Combine(pc.BaseDir, "media", "photos", "a.jpg"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await pc.Sync();
        var f = pc.LastFiles;
        Check(f.FailedUploads == 1 && f.Uploaded == 1 && f.FailedLine is { } line && line.StartsWith("1 fichier non envoyé : media/photos/a.jpg"),
            $"le fichier verrouille est compte, l'autre part ({f.FailedLine})");
    }
    await phone.Sync();
    Check(phone.Get("Houmous") is not null && phone.FileBytes("media/photos/b.jpg") is not null, "les lignes et l'autre fichier sont arrives");
    await pc.Sync(); await phone.Sync();
    Check(pc.LastFiles.FailedUploads == 0 && phone.FileBytes("media/photos/a.jpg") is not null, "deverrouille, il part a la synchro suivante");
});

// 28. Collections' « Envies » (WishItem: À lire, À jouer, À acheter) and Art › Inspirations (Inspiration), the tables of
// schema v23, with the real catalogue entries and the PC's columns: a new row, an edit, the bin and a « Lu ✓ » (row gone).
await Scenario("28. Envies et inspirations : ajout, modification, corbeille et rangement passent d'un appareil a l'autre", async lab =>
{
    var tables = AkashicCatalog.Tables.Where(t => t.EntityType is "WishItem" or "Inspiration").ToList();
    Check(tables.Count == 2 && tables.All(t => t.MatchColumns is ["CreatedAt"]), "le catalogue synchronise WishItem et Inspiration, reconnus par leur date de creation");
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    foreach (var d in new[] { pc, phone })
    {
        d.Sql("CREATE TABLE WishItem (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, List TEXT NOT NULL, Title TEXT NOT NULL, Kind TEXT NOT NULL, Priority INTEGER NOT NULL, CoverImagePath TEXT, Note TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, DeletedAt TEXT);" +
              "CREATE TABLE Inspiration (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Kind TEXT NOT NULL, Title TEXT NOT NULL, Body TEXT NOT NULL, Author TEXT, Tags TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, DeletedAt TEXT);");
        d.UseCatalogue(tables);
    }
    phone.Sql("INSERT INTO WishItem (List, Title, Kind, Priority, CoverImagePath, Note, CreatedAt, UpdatedAt) VALUES ('Lire', 'Tower Dungeon', 'Manga', 3, NULL, '', '2026-12-09T10:00:00.0000000', '2026-12-09T10:00:00.0000000');" +
              "INSERT INTO WishItem (List, Title, Kind, Priority, CoverImagePath, Note, CreatedAt, UpdatedAt) VALUES ('Acheter', 'Nana', 'Manga', 2, NULL, '', '2026-12-09T10:01:00.0000000', '2026-12-09T10:01:00.0000000');");
    pc.Sql("INSERT INTO Inspiration (Kind, Title, Body, Author, Tags, CreatedAt, UpdatedAt) VALUES ('Citation', '', 'Ce n''est pas le danger\nque j''aime.', 'Antoine de Saint-Exupéry', 'courage', '2026-12-09T11:00:00.0000000', '2026-12-09T11:00:00.0000000')");
    await phone.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM WishItem WHERE List = 'Lire' AND Kind = 'Manga' AND Priority = 3") == 1 && pc.Long("SELECT COUNT(*) FROM WishItem") == 2,
        "les envies du telephone arrivent sur le PC, liste, sorte et priorite comprises");
    Check(phone.Text("SELECT Body FROM Inspiration") == "Ce n'est pas le danger\nque j'aime." && phone.Text("SELECT Author FROM Inspiration") == "Antoine de Saint-Exupéry",
        "l'inspiration du PC arrive sur le telephone, texte tel quel");

    // PC: « Acheté ✓ » on the manga moves it to « À lire »; phone: the quote goes to the bin; PC: « Lu ✓ » on Tower Dungeon (row gone).
    pc.Sql("UPDATE WishItem SET List = 'Lire', UpdatedAt = '2026-12-09T12:00:00.0000000' WHERE Title = 'Nana'");
    phone.Sql("UPDATE Inspiration SET DeletedAt = '2026-12-09T12:05:00'");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(phone.Long("SELECT COUNT(*) FROM WishItem WHERE List = 'Lire'") == 2 && pc.Text("SELECT DeletedAt FROM Inspiration") == "2026-12-09T12:05:00",
        "le changement de liste et la mise a la corbeille passent");
    pc.Sql("DELETE FROM WishItem WHERE Title = 'Tower Dungeon'");
    await pc.Sync(); await phone.Sync();
    Check(phone.Long("SELECT COUNT(*) FROM WishItem WHERE Title = 'Tower Dungeon'") == 0 && phone.Long("SELECT COUNT(*) FROM WishItem") == 1, "range dans Collections : la ligne part aussi du telephone");
    var quiet = new[] { await pc.Sync(), await phone.Sync() };
    Check(quiet.All(x => x.NothingToDo) && pc.Long("SELECT COUNT(*) FROM sync_failed") + phone.Long("SELECT COUNT(*) FROM sync_failed") == 0, "plus rien a echanger, aucune ligne refusee");
});

// 28c. « Blind test » (Room v29): the record is the best game of both devices.
await Scenario("28c. Blind test : les parties des deux appareils se rejoignent", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    foreach (var d in new[] { pc, phone })
    {
        d.Sql("CREATE TABLE BlindTestGame (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, PlayedAt TEXT NOT NULL, Source TEXT NOT NULL, Hard INTEGER NOT NULL, Songs INTEGER NOT NULL, Score INTEGER NOT NULL);");
        d.UseCatalogue(AkashicCatalog.Tables.Where(t => t.EntityType == "BlindTestGame").ToList());
    }
    pc.Sql("INSERT INTO BlindTestGame (PlayedAt, Source, Hard, Songs, Score) VALUES ('2026-12-26T10:00:00', 'mood:Nuit', 0, 10, 62)");
    phone.Sql("INSERT INTO BlindTestGame (PlayedAt, Source, Hard, Songs, Score) VALUES ('2026-12-26T11:00:00', 'mood:Nuit', 0, 10, 66)");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    const string both = "SELECT COUNT(*) || '/' || MAX(Score) FROM BlindTestGame WHERE Source = 'mood:Nuit' AND Hard = 0 AND Songs = 10";
    Check(pc.Text(both) == "2/66" && phone.Text(both) == "2/66", "deux parties et le meme record des deux cotes");
    var quiet = new[] { await pc.Sync(), await phone.Sync() };
    Check(quiet.All(x => x.NothingToDo) && pc.Long("SELECT COUNT(*) FROM sync_failed") + phone.Long("SELECT COUNT(*) FROM sync_failed") == 0, "plus rien a echanger, aucune ligne refusee");
});

// 28c. « Carnet » (Room v30): two friends with the same first name stay two cards; an edit on each side of one card is kept.
await Scenario("28c. Carnet d'adresses : fiches et modifications passent d'un appareil a l'autre", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    foreach (var d in new[] { pc, phone })
    {
        d.Sql("CREATE TABLE Contact (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Name TEXT NOT NULL, Address TEXT NOT NULL, Phone TEXT NOT NULL, Email TEXT NOT NULL, Notes TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT);");
        d.UseCatalogue(AkashicCatalog.Tables.Where(t => t.EntityType == "Contact").ToList());
    }
    pc.Sql("INSERT INTO Contact (Name, Address, Phone, Email, Notes, CreatedAt) VALUES ('Alex', '1 rue A', '', '', '', '2026-12-28T10:00:00')");
    phone.Sql("INSERT INTO Contact (Name, Address, Phone, Email, Notes, CreatedAt) VALUES ('Alex', '2 rue B', '', '', '', '2026-12-28T11:00:00')");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    Check(pc.Long("SELECT COUNT(*) FROM Contact") == 2 && phone.Long("SELECT COUNT(*) FROM Contact") == 2, "deux personnes du meme prenom restent deux");
    pc.Sql("UPDATE Contact SET Phone = '0612' WHERE Address = '1 rue A'");
    phone.Sql("UPDATE Contact SET Notes = 'code 12' WHERE Address = '1 rue A'");
    await pc.Sync(); await phone.Sync(); await pc.Sync();
    const string card = "SELECT Phone || '/' || Notes FROM Contact WHERE Address = '1 rue A'";
    Check(pc.Text(card) == "0612/code 12" && phone.Text(card) == "0612/code 12", "le numero ajoute sur l'un et le code ajoute sur l'autre sont gardes");
});

// 28b. « Séance de croquis » (Room v28): a session and the pictures it showed, whose row numbers differ on each device.
await Scenario("28b. Seances de croquis : la seance, ses images et sa feuille passent d'un appareil a l'autre", async lab =>
{
    var tables = AkashicCatalog.Tables.Where(t => t.EntityType is "RefBoard" or "RefImage" or "SketchSession" or "SketchShot").ToList();
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone");
    foreach (var d in new[] { pc, phone })
    {
        d.Sql("CREATE TABLE RefBoard (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL);" +
              "CREATE TABLE RefImage (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, BoardId INTEGER, ImagePath TEXT NOT NULL, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT);" +
              "CREATE TABLE SketchSession (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, CreatedAt TEXT NOT NULL, Seconds INTEGER NOT NULL, Boards TEXT NOT NULL, SheetPath TEXT, DeletedAt TEXT);" +
              "CREATE TABLE SketchShot (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, SessionId INTEGER NOT NULL, ImageId INTEGER NOT NULL, Position INTEGER NOT NULL, SeenAt TEXT NOT NULL);");
        d.UseCatalogue(tables);
    }
    pc.Sql("INSERT INTO RefImage (Id, ImagePath, Title, CreatedAt) VALUES (50, 'media\\refs\\a.jpg', 'a', '2026-12-01T10:00:00'), (51, 'media\\refs\\b.jpg', 'b', '2026-12-01T10:01:00')");
    await pc.Sync(); await phone.Sync();
    phone.Sql("INSERT INTO SketchSession (Id, CreatedAt, Seconds, Boards) VALUES (7, '2026-12-26T10:00:00', 120, 'Poses');" +
              "INSERT INTO SketchShot (SessionId, ImageId, Position, SeenAt) SELECT 7, Id, CASE Title WHEN 'b' THEN 0 ELSE 1 END, '2026-12-26T10:0' || Id FROM RefImage;");
    await phone.Sync(); await pc.Sync();
    const string shown = "SELECT group_concat(Title, ',') FROM (SELECT i.Title FROM SketchShot s JOIN SketchSession q ON q.Id = s.SessionId JOIN RefImage i ON i.Id = s.ImageId ORDER BY s.Position)";
    Check(pc.Text(shown) == "b,a" && pc.Long("SELECT Seconds FROM SketchSession") == 120, "la seance du telephone arrive sur le PC, avec les bonnes images dans l'ordre");
    pc.Sql("UPDATE SketchSession SET DeletedAt = '2026-12-26T12:00:00'");
    await pc.Sync(); await phone.Sync();
    Check(phone.Text("SELECT DeletedAt FROM SketchSession") == "2026-12-26T12:00:00", "la mise a la corbeille passe");
    var quiet = new[] { await pc.Sync(), await phone.Sync() };
    Check(quiet.All(x => x.NothingToDo) && pc.Long("SELECT COUNT(*) FROM sync_failed") + phone.Long("SELECT COUNT(*) FROM sync_failed") == 0, "plus rien a echanger, aucune ligne refusee");
});

// 29. After a restore, each device sends all its rows again (25), and one device's copy can be the older one. The PC
// edits a recipe the hub never hears about before it dies; the phone, which still has the version before, must not
// send it back over the PC's edit. The other way round: the phone's last edit reached the hub after the backup, the PC
// never got it, and the PC (first back) sends its older copy: the phone's edit stays. A recipe deleted after the
// backup stays deleted (the restored hub still has it: the delete is sent again).
await Scenario("29. Serveur remis : la copie plus ancienne d'un appareil n'ecrase pas la modification de l'autre", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Houmous", "Taboule", "Falafels", "Moutabal");
    var backup = lab.BackupHub();
    var t0 = DateTime.UtcNow;

    phone.Clock = t0.AddHours(1);
    phone.Edit("Houmous", "plus de tahini");
    await phone.Sync(); await pc.Sync();
    pc.DeleteByTitle("Falafels");
    await pc.Sync(); await phone.Sync();
    Check(phone.Field("Houmous", "Notes") == "plus de tahini" && phone.Get("Falafels") is null && pc.Field("Houmous", "Notes") == "plus de tahini",
        "avant la panne : les deux appareils sont d'accord");

    phone.Clock = t0.AddHours(2);
    phone.Edit("Taboule", "persil plat");
    await phone.Sync();                            // reaches the hub after the backup; the PC never gets it
    pc.Clock = t0.AddHours(3);
    pc.Edit("Houmous", "plus de tahini, et du cumin"); // never reaches the hub before it dies

    await lab.RestoreHubAsync(backup);

    var first = await pc.Sync();
    Check(first.HubRestored, $"le PC repart sur le serveur remis [{first}]");
    await phone.Sync(); await pc.Sync(); await phone.Sync();
    Check(pc.Field("Houmous", "Notes") == "plus de tahini, et du cumin" && phone.Field("Houmous", "Notes") == "plus de tahini, et du cumin",
        $"la modification du PC est gardee partout (telephone : « {phone.Field("Houmous", "Notes")} »)");
    Check(pc.Field("Taboule", "Notes") == "persil plat" && phone.Field("Taboule", "Notes") == "persil plat",
        $"la modification du telephone n'est pas ecrasee par la copie plus ancienne du PC (PC : « {pc.Field("Taboule", "Notes")} »)");
    Check(pc.Get("Falafels") is null && phone.Get("Falafels") is null, "la recette supprimee apres la sauvegarde reste supprimee");
    Check(pc.Get("Moutabal") is not null && phone.Get("Moutabal") is not null, "le reste est la");
    Check(SyncEngine.WireDump(pc.DbPath, Lab.Tables).SequenceEqual(SyncEngine.WireDump(phone.DbPath, Lab.Tables)), "PC et telephone identiques, ligne a ligne");
    var quiet = new[] { await pc.Sync(), await phone.Sync() };
    Check(quiet.All(x => x.NothingToDo), "puis plus rien a echanger");
    var tablet = await lab.Device("tablette");
    await tablet.Sync();
    Check(tablet.Get("Falafels") is null && tablet.Field("Houmous", "Notes") == "plus de tahini, et du cumin" && tablet.Field("Taboule", "Notes") == "persil plat",
        "un nouvel appareil recoit la meme chose");
});

// 30. « Supprimé ici, modifié là : gardé » is written with the row it is about: a run that fails after the pull (the
// answer to the push lost) does not lose the notice.
await Scenario("30. L'avis « garde » survit a une synchro qui echoue apres la reception", async lab =>
{
    var (pc, phone) = await lab.SeededPair("Taboule");
    SyncTable[] withNotices = [.. Lab.Tables, new("SyncNotice", "SyncNotice")];
    foreach (var d in new[] { pc, phone }) { d.Sql(SyncNotices.CreateSql); d.UseCatalogue(withNotices); }
    await pc.Sync(); await phone.Sync();
    pc.DeleteByTitle("Taboule");
    phone.Edit("Taboule", "menthe fraiche");
    await pc.Sync();
    phone.DropNextPushAnswer();
    var failed = false;
    SyncReport? r = null;
    try { r = await phone.Sync(); } catch (Exception) { failed = true; }
    Check(failed, $"la synchro du telephone echoue apres avoir recu la suppression [{r}]");
    Check(SyncNotices.Publish(phone.DbPath, phone.Name, []) == 1 && SyncNotices.List(phone.DbPath).Count(n => n.Kind == "revived") == 1,
        "l'avis « garde » est la quand meme");
    var again = await phone.Sync();
    Check(SyncNotices.Publish(phone.DbPath, phone.Name, again.Revived) == 0 && SyncNotices.List(phone.DbPath).Count(n => n.Kind == "revived") == 1, "et une seule fois");
    await phone.Sync(); await pc.Sync();
    Check(pc.Field("Taboule", "Notes") == "menthe fraiche" && SyncNotices.List(pc.DbPath).Count(n => n.Kind == "revived") == 1, "la recette et l'avis arrivent sur le PC");
});

// 31. A file that cannot be written here goes to the back of the queue: it no longer takes the time budget of the files
// after it at every run (here a budget of one file per run, and a folder where the first picture must go).
await Scenario("31. Un fichier qui echoue passe en dernier et ne bloque plus les suivants", async lab =>
{
    var pc = await lab.Device("pc");
    var phone = await lab.Device("phone", budgetMs: 0);
    pc.AddPhoto("media/photos/a.jpg", [1, 2, 3], "a");
    pc.AddPhoto("media/photos/b.jpg", [4, 5, 6], "b");
    await pc.Sync();
    Directory.CreateDirectory(Path.Combine(phone.BaseDir, "media", "photos", "a.jpg")); // cannot be written: a folder is in the way
    await phone.Sync();
    var first = phone.LastFiles;
    await phone.Sync();
    Check(first.FailedDownloads == 1 && phone.FileBytes("media/photos/b.jpg") is not null,
        $"le fichier en echec passe apres l'autre, qui arrive ({first.FailedDownloads} echec, b : {phone.FileBytes("media/photos/b.jpg") is not null})");
    var now = DateTime.UtcNow;
    var order = FileSync.FetchOrder(["music/x.mp3", "media/a.jpg", "media/b.jpg"], new Dictionary<string, DateTime> { ["media/a.jpg"] = now.AddMinutes(5) }, now);
    var later = FileSync.FetchOrder(["music/x.mp3", "media/a.jpg", "media/b.jpg"], new Dictionary<string, DateTime> { ["media/a.jpg"] = now.AddMinutes(-1) }, now);
    Check(order.SequenceEqual(["media/b.jpg", "music/x.mp3", "media/a.jpg"]) && later.SequenceEqual(["media/a.jpg", "media/b.jpg", "music/x.mp3"]),
        $"l'ordre : images, musique, puis ce qui a echoue ; a l'heure dite il reprend sa place ({string.Join(", ", order)})");
});

Console.WriteLine($"\n{passed} verifications reussies, {failures} en echec.");
return failures == 0 ? 0 : 1;
