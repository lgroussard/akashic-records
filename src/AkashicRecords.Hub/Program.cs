using AkashicRecords.Hub;

// Akashic sync hub.
//   AkashicRecords.Hub                 run the server (console, Windows service or systemd)
//   AkashicRecords.Hub pair            print a one-time pairing code
//   AkashicRecords.Hub devices         list paired devices
//   AkashicRecords.Hub revoke <id>     revoke a device's token
//   AkashicRecords.Hub new-journal     give the journal a new id after a restore by hand (HubStore.Journal.cs)
//   AkashicRecords.Hub config          print the effective settings
//   AkashicRecords.Hub status          health, versions, room, last backup, mailbox, yt-dlp, devices (HubStatus.cs)
//   AkashicRecords.Hub mail            set the bookings mailbox (asks for it, password included; see MailIntake.cs)
//   AkashicRecords.Hub mail-test [folder] [deposer]   read the test mails offline; "deposer" also puts them in the mailbox
//   AkashicRecords.Hub mail-test envoyer <address>    really send them, from that Infomaniak address to itself (SMTP)
//   AkashicRecords.Hub index-disk <root> <out.json>   measure a disk folder by folder (run as root, see DiskIndex.cs)
//   AkashicRecords.Hub disk-health [out.json]          read the server disk's health (run as root, see DiskHealth.cs)
// Settings: see HubOptions (hub.json, hub.local.json, AKASHIC_HUB_* variables, --Hub:Key=value).

var command = args.Length > 0 && !args[0].StartsWith('-') ? args[0].ToLowerInvariant() : null;
if (command is null)
{
    HubApp.Build(args).Run();
    return 0;
}

// Measuring the disk needs no settings nor database (it runs as root, apart from the server).
// The server disk's health, as root too (DiskHealth.cs; akashic-disk-health.timer).
if (command == "disk-health") return DiskHealth.Run(args.Length > 1 ? args[1] : Path.Combine("/var/lib/akashic-hub", DiskHealth.FileName));

if (command == "index-disk")
{
    if (args.Length < 3) { Console.Error.WriteLine("Usage : AkashicRecords.Hub index-disk <dossier> <sortie.json>"); return 2; }
    return DiskIndex.Run(args[1], args[2]);
}

try
{
    var rest = args.Skip(1).ToArray();
    var options = HubOptions.Load(rest.Where(a => a.StartsWith("--")).ToArray());

    if (command == "mail") return await MailWorker.SetupAsync(options);
    if (command == "mail-test")
    {
        var words = rest.Where(a => !a.StartsWith("--")).ToList();
        var deposit = words.Remove("deposer");
        string? sendTo = null;
        var at = words.IndexOf("envoyer");
        if (at >= 0)
        {
            if (at + 1 >= words.Count) { Console.Error.WriteLine("Usage : AkashicRecords.Hub mail-test envoyer <adresse> [dossier]"); return 2; }
            sendTo = words[at + 1];
            words.RemoveRange(at, 2);
        }
        return await MailWorker.TestAsync(options, words.FirstOrDefault(), deposit, sendTo);
    }

    if (command == "config")
    {
        Console.WriteLine($"Adresse   : {options.EffectiveUrl}");
        Console.WriteLine($"Donnees   : {options.DataDir}");
        Console.WriteLine($"Retention : {options.RetentionDays} jours");
        Console.WriteLine($"Types     : {string.Join(", ", options.EntityTypes)}");
        return 0;
    }

    if (command == "status") return await HubStatus.RunAsync(options, Console.Out);

    Directory.CreateDirectory(options.DataDir);
    var store = new HubStore(options.DatabasePath); // same SQLite file as the running server

    switch (command)
    {
        case "pair":
            var code = store.CreatePairCode(options.PairCodeMinutes);
            Console.WriteLine($"Code d'appairage : {code[..4]} {code[4..]}");
            Console.WriteLine($"Valable {options.PairCodeMinutes} minutes, pour un seul appareil.");
            return 0;

        case "devices":
            var devices = store.Devices();
            if (devices.Count == 0) Console.WriteLine("Aucun appareil appaire.");
            foreach (var d in devices)
                Console.WriteLine($"{d.DeviceId}  {d.Name}  appaire {d.CreatedAt[..10]}  vu {d.LastSeenAt?[..16] ?? "jamais"}{(d.Revoked ? "  [REVOQUE]" : "")}");
            return 0;

        case "revoke":
            var id = rest.FirstOrDefault(a => !a.StartsWith("--"));
            if (id is null) { Console.Error.WriteLine("Usage : AkashicRecords.Hub revoke <device_id>"); return 2; }
            var done = store.Revoke(id);
            Console.WriteLine(done ? $"Appareil '{id}' revoque : son jeton ne marche plus." : $"Aucun appareil actif '{id}'.");
            return done ? 0 : 1;

        case "new-journal":
            // After putting hub.db back from a backup by hand (GUIDE-REPRISE.md §6), hub stopped: restore.sh does it.
            var journal = HubStore.NewJournal(options.DatabasePath);
            Console.WriteLine($"Nouveau journal : {journal}. Chaque appareil repartira avec ce serveur a sa prochaine synchro (tout renvoye, rien supprime).");
            return 0;

        default:
            Console.Error.WriteLine($"Commande inconnue : {command}. Commandes : status, pair, devices, revoke <id>, new-journal, config, mail, mail-test.");
            return 2;
    }
}
catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine($"Impossible d'ouvrir les donnees du hub : {ex.Message}");
    Console.Error.WriteLine("Lance cette commande avec les memes droits que le service (Windows : PowerShell administrateur ; Linux : sudo -u akashic).");
    return 3;
}
