using System.Globalization;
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
/// tickets becoming tickets (Billets) linked to it. A booking already added is never added twice: a new time for it
/// moves its event, a cancellation puts the event in the Akashic bin; PDFs sent alone become tickets on their day.
/// The state (last mail read, bookings added) is &lt;data&gt;/mail-state.json.
/// </summary>
public sealed class MailWorker(HubOptions options, HubStore store, BlobStore blobs, RequestLog log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    public static string SettingsPath(HubOptions o) => Path.Combine(o.DataDir, "mail.json");
    private string StatePath => Path.Combine(options.DataDir, "mail-state.json");

    /// <summary>mail-state.json. Added = keys of bookings already added (older keys held the time; kept so nothing
    /// comes twice). Events = per booking key, the event it became and what was last written to it, so a new time
    /// moves that event and a cancellation puts it in the bin. Pdfs = content hashes of the tickets already added.</summary>
    public sealed class State
    {
        public uint UidValidity { get; set; }
        public uint LastUid { get; set; }
        public List<string> Added { get; set; } = new();
        public Dictionary<string, BookedEvent> Events { get; set; } = new();
        public List<string> Pdfs { get; set; } = new();
        public string? LastCheck { get; set; }
        public string? LastProblem { get; set; }
    }

    /// <summary>The event a booking became (its sync id), and the time and title last written to it.</summary>
    public sealed class BookedEvent
    {
        public string EventId { get; set; } = "";
        public string When { get; set; } = "";
        public string Title { get; set; } = "";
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

        var added = await ReadMailsAsync(state, uids.Select(u => u.Id), async id =>
            await AddAsync(await folder.GetMessageAsync(new UniqueId(folder.UidValidity, id), ct), state, ct), WriteState);
        state.LastCheck = DateTime.Now.ToString("s");
        state.LastProblem = null;
        WriteState(state);
        await imap.DisconnectAsync(true, ct);
        if (added > 0) log.Info($"mail: {added} réservation(s) ajoutée(s) au calendrier");
    }

    /// <summary>
    /// The new mails, in order, each one into the calendar (<paramref name="add"/>), the state written after each mail
    /// and also when one fails (a dropped connection, the hub stopping, a power cut on the next one): what was added
    /// stays remembered, so the next pass never adds it again (a booking with no number has nothing else to be found by).
    /// Returns how many bookings were added.
    /// </summary>
    public static async Task<int> ReadMailsAsync(State state, IEnumerable<uint> uids, Func<uint, Task<int>> add, Action<State> save)
    {
        var added = 0;
        var first = state.LastUid == 0; // a first look (or a rebuilt mailbox) reads the last 60 days, whatever their number
        foreach (var uid in uids.OrderBy(u => u))
        {
            if (!first && uid <= state.LastUid) continue;
            try
            {
                added += await add(uid);
                state.LastUid = Math.Max(state.LastUid, uid);
            }
            finally
            {
                save(state);
            }
        }
        return added;
    }

    /// <summary>The bookings of one mail into the calendar (and its PDF tickets). Returns how many were added.</summary>
    private async Task<int> AddAsync(MimeMessage message, State state, CancellationToken ct)
    {
        var (bookings, pdfs) = await ReadAsync(message, ct);
        var outcomes = await ApplyAsync(store, blobs, state, bookings, pdfs, message.Subject ?? "", Received(message), ct);
        return outcomes.Count(o => o != Seen);
    }

    // What ApplyAsync did with each booking (and with the PDFs of a mail without one).
    public const string Added = "ajouté", Moved = "déplacé", Cancelled = "annulé", Seen = "déjà vu", TicketsOnly = "billets seuls";

    /// <summary>
    /// One mail into the calendar. A booking not seen yet becomes an event (the mail's PDFs, its tickets, go with the
    /// first one: a return trip's two legs share one PDF). One already there is moved when its time changed (a
    /// reschedule: same booking, new time), its tickets with it, or put in the Akashic bin when the mail cancels it.
    /// PDFs of a mail with no booking still become tickets, on the day the mail came; a PDF already added is not added
    /// again. Returns one outcome per booking (and <see cref="TicketsOnly"/> for PDFs alone).
    /// </summary>
    public static async Task<List<string>> ApplyAsync(HubStore store, BlobStore blobs, State state, List<Booking> bookings,
        List<(string Name, byte[] Bytes)> pdfs, string subject, DateTime received, CancellationToken ct)
    {
        var outcomes = new List<string>();
        var pending = pdfs.ToList(); // the PDFs not placed yet
        async Task<List<(string Name, string Hash, long Size)>> TakeTickets(string? eventId = null)
        {
            var list = new List<(string Name, string Hash, long Size)>();
            // The files of the event's tickets: a booking added before Pdfs was kept has its tickets there only.
            var onEvent = eventId is null ? new HashSet<string>() : TicketHashes(store, eventId);
            foreach (var (name, bytes) in pending)
            {
                using var s = new MemoryStream(bytes);
                var saved = await blobs.SaveAsync(s, null, long.MaxValue, ct);
                if (state.Pdfs.Contains(saved.Hash) || onEvent.Contains(saved.Hash)) continue; // the same ticket came before (a reminder)
                list.Add((name, saved.Hash, saved.Size));
            }
            pending.Clear();
            return list;
        }
        bool Ok(PushResponse r) => r.Results.All(x => x.Status != MutationStatus.Conflict);

        foreach (var b in bookings)
        {
            var (eventId, record) = FindEvent(store, state, b);
            if (b.Cancelled)
            {
                if (eventId is null || store.Current("CalendarEvent", eventId) is not { } row) { outcomes.Add(Seen); continue; }
                // Its tickets go to the bin with it, under the same stamp (as an album takes its photos along).
                var stamp = new Dictionary<string, object?> { ["DeletedAt"] = DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) };
                var bin = new List<Mutation> { Change("CalendarEvent", eventId, store.Rev("CalendarEvent", eventId), Set(row, stamp)) };
                foreach (var t in store.LiveIdsWhere("Ticket", ("EventId", eventId)))
                    if (store.Current("Ticket", t) is { } ticket && !Binned(ticket))
                        bin.Add(Change("Ticket", t, store.Rev("Ticket", t), Set(ticket, stamp)));
                if (!Ok(store.Push(HubStore.HubDevice, bin))) continue;
                state.Events.Remove(b.Key);
                outcomes.Add(Cancelled);
                continue;
            }
            if (eventId is null)
            {
                // Added before (under its key, or its key from before 9 December 2026) and no longer in the calendar: the
                // user removed it, nothing comes back.
                if (state.Added.Contains(b.Key) || (b.OldKey.Length > 0 && state.Added.Contains(b.OldKey))) { outcomes.Add(Seen); continue; }
                var tickets = await TakeTickets();
                var rows = Rows(b, tickets);
                if (!Ok(store.Push(HubStore.HubDevice, rows))) continue;
                state.Added.Add(b.Key);
                state.Events[b.Key] = new BookedEvent { EventId = rows[0].EntityId, When = WhenOf(b), Title = b.Title };
                state.Pdfs.AddRange(tickets.Select(t => t.Hash));
                outcomes.Add(Added);
                continue;
            }
            var current = store.Current("CalendarEvent", eventId)!.Value;
            var outcome = Seen;
            // A new time: the event moves (its title too, unless renamed by hand since), and its tickets with it.
            if (WhenOf(b) != (record?.When ?? WhenOf(current)))
            {
                var title = Text(current, "Title");
                var change = new Dictionary<string, object?>
                {
                    ["Date"] = b.Date.ToString("O"), ["EndDate"] = b.EndDate?.ToString("O"), ["StartHour"] = b.Hour, ["StartMinute"] = b.Minute,
                };
                if (title == (record?.Title ?? title) || title.StartsWith(b.Stem, StringComparison.Ordinal)) change["Title"] = b.Title;
                if (b.Location.Length > 0) change["Location"] = b.Location;
                if (!Ok(store.Push(HubStore.HubDevice, [Change("CalendarEvent", eventId, store.Rev("CalendarEvent", eventId), Set(current, change))]))) continue;
                MoveTickets(store, eventId, current, b);
                outcome = Moved;
            }
            state.Events[b.Key] = new BookedEvent { EventId = eventId, When = WhenOf(b), Title = b.Title };
            if (!state.Added.Contains(b.Key)) state.Added.Add(b.Key);
            // Tickets sent later for a booking already in (the e-tickets after the confirmation).
            if (pending.Count > 0)
            {
                var tickets = await TakeTickets(eventId);
                if (tickets.Count > 0 && Ok(store.Push(HubStore.HubDevice, TicketRows(b, eventId, Text(store.Current("CalendarEvent", eventId)!.Value, "Title"), tickets))))
                {
                    state.Pdfs.AddRange(tickets.Select(t => t.Hash));
                    if (outcome == Seen) outcome = Added;
                }
            }
            outcomes.Add(outcome);
        }

        // A mail with PDFs and no booking (a ticket sent on its own): the tickets go on the day the mail came, under its subject.
        if (bookings.Count == 0 && pending.Count > 0)
        {
            var tickets = await TakeTickets();
            if (tickets.Count > 0)
            {
                var day = new Booking("", subject.Trim(), Bookings.Autre, received.Date, null, null, null, "", "");
                if (Ok(store.Push(HubStore.HubDevice, TicketRows(day, null, subject.Trim(), tickets))))
                {
                    state.Pdfs.AddRange(tickets.Select(t => t.Hash));
                    outcomes.Add(TicketsOnly);
                }
            }
        }
        return outcomes;
    }

    private static DateTime Received(MimeMessage message) => message.Date == DateTimeOffset.MinValue ? DateTime.Now : message.Date.LocalDateTime;

    // The time a booking or an event row says, compared to tell a reschedule from a reminder.
    private static string WhenOf(Booking b) => $"{b.Date:yyyy-MM-dd}|{b.EndDate:yyyy-MM-dd}|{b.Hour}|{b.Minute}";

    private static string WhenOf(JsonElement row)
    {
        string Day(string f) => Text(row, f) is { Length: >= 10 } d ? d[..10] : "";
        string Num(string f) => row.TryGetProperty(f, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";
        return $"{Day("Date")}|{Day("EndDate")}|{Num("StartHour")}|{Num("StartMinute")}";
    }

    private static string Text(JsonElement row, string field) =>
        row.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>
    /// The live event a booking already became: the one remembered for its key, else (a booking added before the
    /// events were remembered) a hub-made event whose notes carry the same booking number and whose title has the same
    /// route. A booking listed under its key from before 9 December 2026 (that key held the time, so this is the same
    /// time): the hub-made event of that title on that day. Events put in the bin are not found (a new booking adds a new one).
    /// </summary>
    private static (string? EventId, BookedEvent? Record) FindEvent(HubStore store, State state, Booking b)
    {
        if (state.Events.TryGetValue(b.Key, out var rec) && store.Current("CalendarEvent", rec.EventId) is { } row && !Binned(row))
            return (rec.EventId, rec);
        if (b.Reference.Length > 0
            && FirstEvent(store, p => Text(p, "Notes").Contains($"Réservation {b.Reference}.", StringComparison.Ordinal)
                                      && Text(p, "Title").StartsWith(b.Stem, StringComparison.Ordinal)) is { } byNumber)
            return (byNumber, null);
        if (b.OldKey.Length > 0 && state.Added.Contains(b.OldKey))
        {
            // Not an event another booking already holds (two bookings of one title on one day stay two).
            var held = state.Events.Values.Select(v => v.EventId).ToHashSet();
            var day = b.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return (FirstEvent(store, (id, p) => !held.Contains(id) && Text(p, "Title") == b.Title && Text(p, "Date").StartsWith(day, StringComparison.Ordinal)
                                                 && Text(p, "Notes").Contains("Ajouté depuis un mail", StringComparison.Ordinal)), null);
        }
        return (null, null);
    }

    private static string? FirstEvent(HubStore store, Func<JsonElement, bool> match) => FirstEvent(store, (_, p) => match(p));

    /// <summary>The first live calendar event (not in the bin) that matches; null when none.</summary>
    private static string? FirstEvent(HubStore store, Func<string, JsonElement, bool> match)
    {
        string? afterType = null, afterId = null;
        while (true)
        {
            var page = store.Snapshot("CalendarEvent", afterType, afterId, 500);
            foreach (var e in page.Entities)
            {
                if (e.Deleted || e.Payload is not { } p || Binned(p)) continue;
                if (match(e.EntityId, p)) return e.EntityId;
            }
            if (!page.HasMore) return null;
            (afterType, afterId) = (page.NextAfterType, page.NextAfterId);
        }
    }

    private static bool Binned(JsonElement row) => Text(row, "DeletedAt").Length > 0;

    /// <summary>The content hashes of the files of an event's tickets (those not in the bin).</summary>
    private static HashSet<string> TicketHashes(HubStore store, string eventId)
    {
        var hashes = new HashSet<string>();
        foreach (var id in store.LiveIdsWhere("Ticket", ("EventId", eventId)))
            if (store.Current("Ticket", id) is { } t && !Binned(t) && Text(t, "FilePath") is { Length: > 0 } path && store.FileHash(path) is { } hash)
                hashes.Add(hash);
        return hashes;
    }

    /// <summary>A row with some fields changed, every other field kept as it is.</summary>
    private static JsonElement Set(JsonElement row, Dictionary<string, object?> change)
    {
        var all = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(row.GetRawText())!
            .ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        foreach (var (k, v) in change) all[k] = v;
        return JsonSerializer.SerializeToElement(all);
    }

    private static Mutation Change(string type, string id, long rev, JsonElement payload) =>
        new(Guid.NewGuid().ToString(), type, id, rev, payload, false);

    /// <summary>The event's tickets move by as many days as it did; one at the old departure time takes the new one.</summary>
    private static void MoveTickets(HubStore store, string eventId, JsonElement before, Booking b)
    {
        if (Text(before, "Date") is not { Length: >= 10 } d || !DateTime.TryParse(d[..10], CultureInfo.InvariantCulture, DateTimeStyles.None, out var oldStart)) return;
        var shift = (b.Date - oldStart.Date).Days;
        string Num(JsonElement r, string f) => r.TryGetProperty(f, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";
        var changes = new List<Mutation>();
        foreach (var id in store.LiveIdsWhere("Ticket", ("EventId", eventId)))
        {
            if (store.Current("Ticket", id) is not { } t) continue;
            var change = new Dictionary<string, object?>();
            if (shift != 0 && DateTime.TryParse(Text(t, "Date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var td))
                change["Date"] = td.AddDays(shift).ToString("yyyy-MM-dd");
            if (Num(t, "Hour") == Num(before, "StartHour") && Num(t, "Minute") == Num(before, "StartMinute") && Num(t, "Hour").Length > 0)
            {
                change["Hour"] = b.Hour;
                change["Minute"] = b.Minute;
            }
            if (change.Count > 0) changes.Add(Change("Ticket", id, store.Rev("Ticket", id), Set(t, change)));
        }
        if (changes.Count > 0) store.Push(HubStore.HubDevice, changes);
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
        var received = Received(message);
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

        var seen = new Dictionary<string, string>(); // booking key → its time, as last read
        var messages = new List<MimeMessage>();
        int total = 0, tickets = 0;
        foreach (var file in files)
        {
            var message = await MimeMessage.LoadAsync(file);
            messages.Add(message);
            var (bookings, pdfs) = await ReadAsync(message, CancellationToken.None);
            Console.WriteLine($"{Path.GetFileName(file)}  — {message.Subject}");
            if (bookings.Count == 0 && pdfs.Count == 0) Console.WriteLine("    (rien : aucune réservation lisible)");
            if (bookings.Count == 0 && pdfs.Count > 0)
            {
                Console.WriteLine($"    billet(s) seul(s), au jour du mail : {string.Join(", ", pdfs.Select(p => $"{p.Name}.pdf"))}");
                tickets += pdfs.Count;
            }
            var first = true;
            foreach (var b in bookings)
            {
                var when = b.Date.ToString("yyyy-MM-dd") + (b.Hour is { } h ? $" {h:00}:{b.Minute ?? 0:00}" : " (journée)")
                    + (b.EndDate is { } e ? $" → {e:yyyy-MM-dd}" : "");
                var kind = b.Kind switch { Bookings.Sortie => "Sortie", Bookings.Voyage => "Voyage", Bookings.Rendezvous => "Rendez-vous", _ => "Autre" };
                if (b.Cancelled)
                {
                    Console.WriteLine($"    {(seen.Remove(b.Key) ? "x annulée, mise à la corbeille : " : "x annulation (événement inconnu ici) : ")}{b.Title}");
                    continue;
                }
                var again = seen.TryGetValue(b.Key, out var before);
                seen[b.Key] = when;
                var withTickets = first && !again && pdfs.Count > 0;
                Console.WriteLine($"    {(!again ? "+ " : before == when ? "= déjà vue, ignorée : " : $"~ déplacée (avant {before}) : ")}{b.Title}");
                Console.WriteLine($"        {when}  [{kind}]  {b.Location}");
                if (b.Notes.Length > 0) Console.WriteLine($"        {b.Notes}");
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
        var row = new Dictionary<string, object?>
        {
            ["Title"] = b.Title, ["Kind"] = b.Kind, ["Date"] = b.Date.ToString("O"), ["EndDate"] = b.EndDate?.ToString("O"),
            ["StartHour"] = b.Hour, ["StartMinute"] = b.Minute, ["RecurringYearly"] = 0, ["Location"] = b.Location,
            ["Notes"] = b.Notes, ["CreatedAt"] = DateTime.Now.ToString("O"),
        };
        var mutations = new List<Mutation> { new(Guid.NewGuid().ToString(), "CalendarEvent", eventId, 0, JsonSerializer.SerializeToElement(row), false) };
        mutations.AddRange(TicketRows(b, eventId, b.Title, tickets));
        return mutations;
    }

    /// <summary>Per PDF ticket: its MediaFile listing then its Ticket row, on the booking's day and time, attached to the
    /// event (its sync id) or, null, to the day alone.</summary>
    public static List<Mutation> TicketRows(Booking b, string? eventId, string eventTitle, IEnumerable<(string Name, string Hash, long Size)> tickets)
    {
        var now = DateTime.Now.ToString("O");
        var mutations = new List<Mutation>();
        foreach (var (name, hash, size) in tickets)
        {
            var path = "media/tickets/" + Guid.NewGuid().ToString("N") + ".pdf";
            mutations.Add(new Mutation(Guid.NewGuid().ToString(), "MediaFile", Guid.NewGuid().ToString(), 0,
                JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["Path"] = path, ["Hash"] = hash, ["Size"] = size }), false));
            var ticket = new Dictionary<string, object?>
            {
                ["Title"] = name.Length > 0 ? name : b.Title.Length > 0 ? b.Title : "Billet", ["FilePath"] = path.Replace('/', '\\'), ["MimeType"] = "application/pdf",
                ["Date"] = b.Date.ToString("yyyy-MM-dd"), ["EventId"] = eventId, ["EventTitle"] = eventTitle, ["CreatedAt"] = now,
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
