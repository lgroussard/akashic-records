using System.Text.Json;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;

namespace AkashicRecords.Hub;

/// <summary>The mailbox the hub reads (&lt;data&gt;/mail.json, written by `AkashicRecords.Hub mail`, readable by the service only).</summary>
public sealed record MailSettings(string Host, int Port, string User, string Password, string Folder);

/// <summary>
/// Bookings by mail. A mailbox of its own (e.g. a free Infomaniak address), to which booking mails are forwarded or
/// sent directly; every 10 minutes the hub reads the new ones (IMAP over TLS, nothing deleted or changed in the
/// mailbox), and each booking found (<see cref="Bookings"/>) becomes a calendar event for every device, its PDF
/// tickets becoming tickets (Billets) linked to it. A booking already added is never added twice.
/// The state (last mail read, bookings added) is &lt;data&gt;/mail-state.json.
/// </summary>
public sealed class MailWorker(HubOptions options, HubStore store, BlobStore blobs, RequestLog log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    public static string SettingsPath(HubOptions o) => Path.Combine(o.DataDir, "mail.json");
    private string StatePath => Path.Combine(options.DataDir, "mail-state.json");

    private sealed class State
    {
        public uint UidValidity { get; set; }
        public uint LastUid { get; set; }
        public List<string> Added { get; set; } = new();
        public string? LastCheck { get; set; }
        public string? LastProblem { get; set; }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Stopping the hub cancels the waits (and a check under way): that is the end of the worker, not an error
        // to log, the way the other workers end (BlobCleaner, DownloadWorker).
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stop);
            while (!stop.IsCancellationRequested)
            {
                if (Load() is { } settings)
                {
                    try { await CheckAsync(settings, stop); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        log.Info("mail: " + ex.GetType().Name + " " + ex.Message);
                        SaveProblem(ex.Message);
                    }
                }
                await Task.Delay(Every, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    private MailSettings? Load()
    {
        try { return File.Exists(SettingsPath(options)) ? JsonSerializer.Deserialize<MailSettings>(File.ReadAllText(SettingsPath(options))) : null; }
        catch (Exception) { return null; }
    }

    private State ReadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    private void WriteState(State s) => File.WriteAllText(StatePath, JsonSerializer.Serialize(s));

    private void SaveProblem(string message)
    {
        var s = ReadState();
        s.LastProblem = message;
        s.LastCheck = DateTime.Now.ToString("s");
        WriteState(s);
    }

    private async Task CheckAsync(MailSettings settings, CancellationToken ct)
    {
        var state = ReadState();
        using var imap = new ImapClient();
        await imap.ConnectAsync(settings.Host, settings.Port, MailKit.Security.SecureSocketOptions.SslOnConnect, ct);
        await imap.AuthenticateAsync(settings.User, settings.Password, ct);
        var folder = await imap.GetFolderAsync(string.IsNullOrEmpty(settings.Folder) ? "INBOX" : settings.Folder, ct);
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);

        IList<UniqueId> uids;
        if (state.UidValidity != folder.UidValidity || state.LastUid == 0)
        {
            // First look (or the mailbox was rebuilt): the mails of the last 60 days.
            uids = await folder.SearchAsync(SearchQuery.DeliveredAfter(DateTime.Today.AddDays(-60)), ct);
            state.UidValidity = folder.UidValidity;
        }
        else
            uids = await folder.SearchAsync(SearchQuery.Uids(new UniqueIdRange(new UniqueId(state.LastUid + 1), UniqueId.MaxValue)), ct);

        var added = 0;
        foreach (var uid in uids.OrderBy(u => u.Id))
        {
            if (uid.Id <= state.LastUid && state.UidValidity == folder.UidValidity && state.LastUid != 0) continue;
            var message = await folder.GetMessageAsync(uid, ct);
            added += await AddAsync(message, state, ct);
            state.LastUid = Math.Max(state.LastUid, uid.Id);
        }
        state.LastCheck = DateTime.Now.ToString("s");
        state.LastProblem = null;
        WriteState(state);
        await imap.DisconnectAsync(true, ct);
        if (added > 0) log.Info($"mail: {added} réservation(s) ajoutée(s) au calendrier");
    }

    /// <summary>The bookings of one mail into the calendar (and its PDF tickets). Returns how many were added.</summary>
    private async Task<int> AddAsync(MimeMessage message, State state, CancellationToken ct)
    {
        var (bookings, pdfs) = await ReadAsync(message, ct);
        var count = 0;
        foreach (var b in bookings)
        {
            if (state.Added.Contains(b.Key)) continue;
            // The tickets only go with the mail's first booking (a return trip's two legs share one PDF).
            var tickets = new List<(string Name, string Hash, long Size)>();
            if (count == 0)
                foreach (var (name, bytes) in pdfs)
                {
                    using var s = new MemoryStream(bytes);
                    var saved = await blobs.SaveAsync(s, null, long.MaxValue, ct);
                    tickets.Add((name, saved.Hash, saved.Size));
                }
            var result = store.Push(HubStore.HubDevice, Rows(b, tickets));
            if (result.Results.Any(r => r.Status == MutationStatus.Conflict)) continue;
            state.Added.Add(b.Key);
            count++;
        }
        return count;
    }

    /// <summary>What one mail holds: its bookings (<see cref="Bookings"/>) and its PDF attachments (the tickets).</summary>
    public static async Task<(List<Booking> Bookings, List<(string Name, byte[] Bytes)> Pdfs)> ReadAsync(MimeMessage message, CancellationToken ct)
    {
        var calendars = new List<string>();
        var pdfs = new List<(string Name, byte[] Bytes)>();
        foreach (var part in message.BodyParts.OfType<MimePart>())
        {
            if (part.Content is null) continue; // an empty part: nothing to read
            if (part.ContentType.IsMimeType("text", "calendar") || (part.FileName ?? "").EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
            {
                using var ms = new MemoryStream();
                await part.Content.DecodeToAsync(ms, ct);
                calendars.Add(System.Text.Encoding.UTF8.GetString(ms.ToArray()));
            }
            else if (part.ContentType.IsMimeType("application", "pdf") && part.IsAttachment)
            {
                using var ms = new MemoryStream();
                await part.Content.DecodeToAsync(ms, ct);
                if (ms.Length is > 0 and < 30_000_000) pdfs.Add((Path.GetFileNameWithoutExtension(part.FileName ?? "Billet"), ms.ToArray()));
            }
        }
        var received = message.Date == DateTimeOffset.MinValue ? DateTime.Now : message.Date.LocalDateTime;
        return (Bookings.Read(message.HtmlBody, calendars, message.Subject ?? "", received), pdfs);
    }

    /// <summary>
    /// `AkashicRecords.Hub mail-test [folder] [deposer]`: the test mails (test-mails/ next to the hub by default).
    /// Without "deposer", nothing leaves this machine: each .eml is read with the worker's own code and what it would
    /// add to the calendar is printed. With "deposer", the mails are also put into the mailbox of mail.json (IMAP
    /// APPEND: nothing is sent to anyone), so the hub's next pass reads them like real ones.
    /// </summary>
    public static async Task<int> TestAsync(HubOptions options, string? dir, bool deposit, string? sendTo = null)
    {
        dir ??= Path.Combine(AppContext.BaseDirectory, "test-mails");
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.eml").OrderBy(f => f, StringComparer.Ordinal).ToArray() : [];
        if (files.Length == 0) { Console.Error.WriteLine($"Aucun fichier .eml dans {dir}"); return 2; }

        var seen = new HashSet<string>();
        var messages = new List<MimeMessage>();
        int total = 0, tickets = 0;
        foreach (var file in files)
        {
            var message = await MimeMessage.LoadAsync(file);
            messages.Add(message);
            var (bookings, pdfs) = await ReadAsync(message, CancellationToken.None);
            Console.WriteLine($"{Path.GetFileName(file)}  — {message.Subject}");
            if (bookings.Count == 0) Console.WriteLine("    (rien : aucune réservation lisible)");
            var first = true;
            foreach (var b in bookings)
            {
                var when = b.Date.ToString("yyyy-MM-dd") + (b.Hour is { } h ? $" {h:00}:{b.Minute ?? 0:00}" : " (journée)")
                    + (b.EndDate is { } e ? $" → {e:yyyy-MM-dd}" : "");
                var kind = b.Kind switch { Bookings.Sortie => "Sortie", Bookings.Voyage => "Voyage", Bookings.Rendezvous => "Rendez-vous", _ => "Autre" };
                var again = !seen.Add(b.Key);
                var withTickets = first && !again && pdfs.Count > 0;
                Console.WriteLine($"    {(again ? "= déjà vue, ignorée : " : "+ ")}{b.Title}");
                Console.WriteLine($"        {when}  [{kind}]  {b.Location}");
                if (withTickets) Console.WriteLine($"        billet(s) : {string.Join(", ", pdfs.Select(p => $"{p.Name}.pdf ({p.Bytes.Length / 1024.0:0.#} Ko)"))}");
                if (!again) { total++; if (withTickets) tickets += pdfs.Count; first = false; }
            }
        }
        Console.WriteLine();
        Console.WriteLine($"{files.Length} mail(s) → {total} événement(s) de calendrier, {tickets} billet(s).");
        if (sendTo is not null) return await SendAsync(messages, sendTo);
        if (!deposit) return 0;

        var path = SettingsPath(options);
        if (!File.Exists(path)) { Console.Error.WriteLine($"Pas de boite configurée ({path}) : lancer d'abord la commande mail."); return 1; }
        var settings = JsonSerializer.Deserialize<MailSettings>(File.ReadAllText(path))!;
        using var imap = new ImapClient();
        await imap.ConnectAsync(settings.Host, settings.Port, MailKit.Security.SecureSocketOptions.SslOnConnect);
        await imap.AuthenticateAsync(settings.User, settings.Password);
        var folder = await imap.GetFolderAsync(string.IsNullOrEmpty(settings.Folder) ? "INBOX" : settings.Folder);
        foreach (var m in messages)
        {
            m.Date = DateTimeOffset.Now; // read as just received
            m.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId("akashic.test");
            await folder.AppendAsync(m, MessageFlags.None);
        }
        await imap.DisconnectAsync(true);
        Console.WriteLine($"{messages.Count} mail(s) déposé(s) dans {settings.User} / {folder.FullName}. Le hub les lira à son prochain passage (10 min au plus).");
        return 0;
    }

    /// <summary>
    /// What a booking becomes in the catalogue: a CalendarEvent row, and per PDF ticket (its file already in the blob
    /// store) the file's MediaFile listing then a Ticket row pointing at the event (references are sync ids on the wire).
    /// </summary>
    public static List<Mutation> Rows(Booking b, IEnumerable<(string Name, string Hash, long Size)> tickets)
    {
        var eventId = Guid.NewGuid().ToString();
        var now = DateTime.Now.ToString("O");
        var row = new Dictionary<string, object?>
        {
            ["Title"] = b.Title, ["Kind"] = b.Kind, ["Date"] = b.Date.ToString("O"), ["EndDate"] = b.EndDate?.ToString("O"),
            ["StartHour"] = b.Hour, ["StartMinute"] = b.Minute, ["RecurringYearly"] = 0, ["Location"] = b.Location,
            ["Notes"] = b.Notes, ["CreatedAt"] = now,
        };
        var mutations = new List<Mutation> { new(Guid.NewGuid().ToString(), "CalendarEvent", eventId, 0, JsonSerializer.SerializeToElement(row), false) };
        foreach (var (name, hash, size) in tickets)
        {
            var path = "media/tickets/" + Guid.NewGuid().ToString("N") + ".pdf";
            mutations.Add(new Mutation(Guid.NewGuid().ToString(), "MediaFile", Guid.NewGuid().ToString(), 0,
                JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["Path"] = path, ["Hash"] = hash, ["Size"] = size }), false));
            var ticket = new Dictionary<string, object?>
            {
                ["Title"] = name.Length > 0 ? name : b.Title, ["FilePath"] = path.Replace('/', '\\'), ["MimeType"] = "application/pdf",
                ["Date"] = b.Date.ToString("yyyy-MM-dd"), ["EventId"] = eventId, ["EventTitle"] = b.Title, ["CreatedAt"] = now,
                ["Hour"] = b.Hour, ["Minute"] = b.Minute,
            };
            mutations.Add(new Mutation(Guid.NewGuid().ToString(), "Ticket", Guid.NewGuid().ToString(), 0, JsonSerializer.SerializeToElement(ticket), false));
        }
        return mutations;
    }

    /// <summary>
    /// `mail-test envoyer &lt;adresse&gt;`: really sends the test mails, from that address to itself, through Infomaniak's
    /// SMTP (the password is typed here, never shown nor kept). From/To are rewritten to the address (the server refuses
    /// another sender); the rest of each mail, booking data and PDF included, goes as written.
    /// </summary>
    private static async Task<int> SendAsync(List<MimeMessage> messages, string address)
    {
        var password = ReadPassword($"Mot de passe de {address} (rien ne s'affiche) : ");
        using var smtp = new MailKit.Net.Smtp.SmtpClient();
        try
        {
            await smtp.ConnectAsync("mail.infomaniak.com", 465, MailKit.Security.SecureSocketOptions.SslOnConnect);
            await smtp.AuthenticateAsync(address, password);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Connexion SMTP refusée : " + ex.Message);
            return 1;
        }
        var sent = 0;
        foreach (var m in messages)
        {
            var name = m.From.Mailboxes.FirstOrDefault()?.Name ?? "Test";
            m.From.Clear(); m.From.Add(new MailboxAddress(name, address));
            m.To.Clear(); m.To.Add(MailboxAddress.Parse(address));
            m.Date = DateTimeOffset.Now;
            m.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId("akashic.test");
            try { await smtp.SendAsync(m); sent++; Console.WriteLine($"  envoyé : {m.Subject}"); }
            catch (Exception ex) { Console.Error.WriteLine($"  ÉCHEC  : {m.Subject} — {ex.Message}"); }
        }
        await smtp.DisconnectAsync(true);
        Console.WriteLine($"{sent}/{messages.Count} mail(s) envoyé(s) à {address}.");
        return sent == messages.Count ? 0 : 1;
    }

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        var password = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (password.Length > 0) password.Length--; continue; }
            password.Append(k.KeyChar);
        }
        Console.WriteLine();
        return password.ToString();
    }

    /// <summary>`AkashicRecords.Hub mail`: asks for the mailbox (the password is typed here, never shown), checks it, keeps it.</summary>
    public static async Task<int> SetupAsync(HubOptions options)
    {
        Console.WriteLine("Boite mail des réservations (IMAP). Entrée = valeur proposée.");
        string Ask(string label, string fallback)
        {
            Console.Write($"{label} [{fallback}] : ");
            var v = Console.ReadLine()?.Trim();
            return string.IsNullOrEmpty(v) ? fallback : v;
        }
        var host = Ask("Serveur", "mail.infomaniak.com");
        var port = int.TryParse(Ask("Port", "993"), out var p) ? p : 993;
        var user = Ask("Adresse", "");
        if (user.Length == 0) { Console.Error.WriteLine("Adresse manquante."); return 2; }
        Console.Write("Mot de passe (rien ne s'affiche) : ");
        var password = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (password.Length > 0) password.Length--; continue; }
            password.Append(k.KeyChar);
        }
        Console.WriteLine();
        var folder = Ask("Dossier", "INBOX");
        var settings = new MailSettings(host, port, user, password.ToString(), folder);
        try
        {
            using var imap = new ImapClient();
            await imap.ConnectAsync(host, port, MailKit.Security.SecureSocketOptions.SslOnConnect);
            await imap.AuthenticateAsync(user, settings.Password);
            var f = await imap.GetFolderAsync(folder);
            await f.OpenAsync(FolderAccess.ReadOnly);
            Console.WriteLine($"Connexion réussie : {f.Count} mail(s) dans {folder}.");
            await imap.DisconnectAsync(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("La connexion a échoué : " + ex.Message);
            return 1;
        }
        Directory.CreateDirectory(options.DataDir);
        var path = SettingsPath(options);
        File.WriteAllText(path, JsonSerializer.Serialize(settings));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Console.WriteLine("Enregistré. Le hub lira cette boite toutes les 10 minutes (les 60 derniers jours au premier passage).");
        return 0;
    }
}
