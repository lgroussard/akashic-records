using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AkashicRecords.Hub;

/// <summary>A booking read from a mail: what goes into the calendar (CalendarEvent's columns) and a key that stays the
/// same when the same booking comes again (a reminder mail, a forward, a new time for it). The key leaves the time out:
/// it is the booking's reference (its number and route, or the invitation's UID), so a reschedule finds the event it
/// moves. Reference = the booking number as written ("" when none); Stem = the title without a train or flight number
/// (a reschedule may change it); Cancelled = a cancellation of that booking. OldKey = the key the hub gave the same
/// booking before 9 December 2026 (it held the departure time): mail-state.json still lists bookings under it.</summary>
public sealed record Booking(
    string Key, string Title, int Kind, DateTime Date, DateTime? EndDate, int? Hour, int? Minute, string Location, string Notes,
    string Reference = "", string Stem = "", bool Cancelled = false, string OldKey = "");

/// <summary>
/// Reads bookings out of a mail, the way mail apps do: the schema.org data booking sites put in their HTML
/// (&lt;script type="application/ld+json"&gt; with a TrainReservation, FlightReservation, LodgingReservation…), else the
/// calendar invitations attached (.ics). Times are kept as written for the place (the wall clock of the departure),
/// UTC times of an invitation are turned into Paris time. Nothing guessed from free text: a mail without either gives
/// nothing.
/// </summary>
public static class Bookings
{
    // CalendarEventKind on the apps: Sortie, Plan, Voyage, Rendezvous, Autre.
    public const int Sortie = 0, Voyage = 2, Rendezvous = 3, Autre = 4;

    private static readonly Regex LdJson = new(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    /// <summary>The bookings of a mail's HTML body and its .ics attachments' text (either may be null/empty).</summary>
    public static List<Booking> Read(string? html, IEnumerable<string> calendars, string subject, DateTime received)
    {
        var found = new List<Booking>();
        if (!string.IsNullOrEmpty(html))
            foreach (Match m in LdJson.Matches(html))
            {
                try
                {
                    using var doc = JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim()));
                    foreach (var node in Flatten(doc.RootElement))
                        if (FromSchema(node, received) is { } b) found.Add(b);
                }
                catch (JsonException) { /* a broken block: the next one may do */ }
            }
        if (found.Count == 0)
            foreach (var ics in calendars)
                found.AddRange(FromIcs(ics, subject, received));
        // One per booking; when a mail both cancels and confirms the same one (a change), the confirmation wins.
        return found.GroupBy(b => b.Key).Select(g => g.LastOrDefault(b => !b.Cancelled) ?? g.First()).ToList();
    }

    // ------------------------------------------------------------------ schema.org

    private static IEnumerable<JsonElement> Flatten(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) foreach (var y in Flatten(x)) yield return y; yield break; }
        if (e.ValueKind != JsonValueKind.Object) yield break;
        if (e.TryGetProperty("@graph", out var graph)) { foreach (var y in Flatten(graph)) yield return y; yield break; }
        yield return e;
    }

    private static string Type(JsonElement e) =>
        e.TryGetProperty("@type", out var t) ? (t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().FirstOrDefault().GetString() : t.GetString()) ?? "" : "";

    private static string? Str(JsonElement e, params string[] path)
    {
        var cur = e;
        foreach (var p in path)
        {
            if (cur.ValueKind == JsonValueKind.Array) cur = cur.EnumerateArray().FirstOrDefault();
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(p, out cur)) return null;
        }
        return cur.ValueKind switch
        {
            JsonValueKind.String => cur.GetString()?.Trim(),
            JsonValueKind.Number => cur.GetRawText(),
            _ => null,
        };
    }

    /// <summary>A place's name: its name, else its city, else its IATA code.</summary>
    private static string Place(JsonElement e, string property) =>
        Str(e, property, "name") ?? Str(e, property, "address", "addressLocality") ?? Str(e, property, "iataCode") ?? Str(e, property) ?? "";

    private static string Address(JsonElement e, string property)
    {
        var parts = new[] { Str(e, property, "address", "streetAddress"), Str(e, property, "address", "postalCode"), Str(e, property, "address", "addressLocality") }
            .Where(p => !string.IsNullOrWhiteSpace(p));
        var text = string.Join(" ", parts);
        return text.Length > 0 ? text : Str(e, property, "address") ?? "";
    }

    /// <summary>A time as written for its place ("2026-12-05T08:12:00+01:00" → 08:12 on the 5th). Null when unreadable.</summary>
    private static DateTime? When(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var o) && Regex.IsMatch(s, @"[+-]\d\d:?\d\d$|Z$"))
            return o.DateTime;
        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static bool HasTime(string? s) => s is not null && s.Contains('T');

    private static Booking? FromSchema(JsonElement r, DateTime received)
    {
        var type = Type(r);
        if (!type.EndsWith("Reservation", StringComparison.Ordinal)) return null;
        var cancelled = Str(r, "reservationStatus") is { } status && status.Contains("Cancelled", StringComparison.OrdinalIgnoreCase);
        var number = Str(r, "reservationNumber") ?? "";
        var f = r.TryGetProperty("reservationFor", out var x) ? (x.ValueKind == JsonValueKind.Array ? x.EnumerateArray().FirstOrDefault() : x) : default;
        string title, location;
        string? start, end = null;
        string? stem = null; // the title without the train / flight number
        var transport = false;
        int kind;
        switch (type)
        {
            case "TrainReservation":
            case "BusReservation":
                {
                    var what = type == "TrainReservation" ? "Train" : "Car";
                    var from = Place(f, type == "TrainReservation" ? "departureStation" : "departureBusStop");
                    var to = Place(f, type == "TrainReservation" ? "arrivalStation" : "arrivalBusStop");
                    var n = Str(f, type == "TrainReservation" ? "trainNumber" : "busNumber");
                    stem = $"{what} {from} → {to}";
                    title = stem + (n is null ? "" : $" ({n})");
                    location = from;
                    start = Str(f, "departureTime");
                    end = Str(f, "arrivalTime");
                    kind = Voyage;
                    transport = true;
                    break;
                }
            case "FlightReservation":
                {
                    var from = Place(f, "departureAirport");
                    var to = Place(f, "arrivalAirport");
                    var n = (Str(f, "airline", "iataCode") ?? "") + (Str(f, "flightNumber") ?? "");
                    stem = $"Vol {from} → {to}";
                    title = stem + (n.Length == 0 ? "" : $" ({n})");
                    location = from;
                    start = Str(f, "departureTime");
                    end = Str(f, "arrivalTime");
                    kind = Voyage;
                    transport = true;
                    break;
                }
            case "LodgingReservation":
                title = "Hébergement : " + (Str(f, "name") ?? "réservation");
                location = Address(r, "reservationFor") is { Length: > 0 } a ? a : Str(f, "name") ?? "";
                start = Str(r, "checkinTime") ?? Str(r, "checkinDate");
                end = Str(r, "checkoutTime") ?? Str(r, "checkoutDate");
                kind = Voyage;
                break;
            case "RentalCarReservation":
                title = "Location de voiture" + (Str(r, "provider", "name") is { } p ? " : " + p : "");
                location = Place(r, "pickupLocation");
                start = Str(r, "pickupTime");
                end = Str(r, "dropoffTime");
                kind = Voyage;
                break;
            case "FoodEstablishmentReservation":
                title = "Restaurant : " + (Str(f, "name") ?? "réservation");
                location = Address(r, "reservationFor") is { Length: > 0 } fa ? fa : Str(f, "name") ?? "";
                start = Str(r, "startTime") ?? Str(f, "startDate");
                kind = Rendezvous;
                break;
            case "EventReservation":
                title = Str(f, "name") ?? "Événement";
                location = Place(f, "location");
                start = Str(f, "startDate");
                end = Str(f, "endDate");
                kind = Sortie;
                break;
            default:
                title = Str(f, "name") ?? type.Replace("Reservation", "");
                location = Place(f, "location");
                start = Str(r, "startTime") ?? Str(f, "startDate");
                kind = Autre;
                break;
        }
        if (When(start) is not { } s) return null;
        var e = When(end);
        var timed = HasTime(start) && !(type == "LodgingReservation" && s.TimeOfDay == TimeSpan.Zero);
        stem = Clean(stem ?? title);
        var notes = (number.Length > 0 ? $"Réservation {number}. " : "") + Arrival(transport, s, e, end)
            + $"Ajouté depuis un mail reçu le {FrenchDay(received)} {received.Year}.";
        // Without the time: a new time for the same booking (same number, same route) is the same key. Without a
        // number, the title and the day stand in for it.
        var key = Hash(type + "|" + (number.Length > 0 ? number + "|" + stem : title + "|" + s.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var oldKey = Hash(type + "|" + (number.Length > 0 ? number : title) + "|" + s.ToString("s", CultureInfo.InvariantCulture));
        return new Booking(key, Clean(title), kind, s.Date, e is { } ed && ed.Date > s.Date ? ed.Date : null,
            timed ? s.Hour : null, timed ? s.Minute : null, Clean(location), notes, number, stem, cancelled, oldKey);
    }

    // The hub runs without cultures (globalization-invariant): French month names written out.
    private static readonly string[] Months = ["janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre"];

    private static string FrenchDay(DateTime d) => $"{d.Day} {Months[d.Month - 1]}";

    /// <summary>A train's, bus's or flight's arrival time, for the notes (the event itself shows the departure):
    /// "Arrivée à 10:20. " the same day, "Arrivée le 6 décembre à 07:15. " another day.</summary>
    private static string Arrival(bool transport, DateTime start, DateTime? end, string? endText)
    {
        if (!transport || end is not { } a || !HasTime(endText) || a <= start) return "";
        return a.Date == start.Date ? $"Arrivée à {a:HH:mm}. " : $"Arrivée le {FrenchDay(a)} à {a:HH:mm}. ";
    }

    // ------------------------------------------------------------------ .ics

    private static IEnumerable<Booking> FromIcs(string ics, string subject, DateTime received)
    {
        // Unfold the folded lines (a line starting with a space continues the previous one).
        var text = Regex.Replace(ics.Replace("\r\n", "\n"), @"\n[ \t]", "");
        // METHOD:CANCEL (the organiser called it off) or an event's STATUS:CANCELLED: a cancellation.
        var cancelAll = Regex.IsMatch(text, @"^METHOD:CANCEL\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var events = Regex.Matches(text, @"BEGIN:VEVENT\n(.*?)END:VEVENT", RegexOptions.Singleline).Select(m => m.Groups[1].Value.Split('\n')).ToList();
        static string? FieldOf(string[] lines, string name) =>
            lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) || l.StartsWith(name + ";", StringComparison.OrdinalIgnoreCase));
        static string Value(string? line) => line is null ? "" : Unescape(line[(line.IndexOf(':') + 1)..]);
        // Events of one invitation sharing a UID without a RECURRENCE-ID (a series written as separate events): per UID,
        // how many. Only those get their start in the key; a series' main event (alone without RECURRENCE-ID) keeps the UID.
        var plainPerUid = events.Where(l => FieldOf(l, "RECURRENCE-ID") is null).Select(l => Value(FieldOf(l, "UID")))
            .Where(u => u.Length > 0).GroupBy(u => u).ToDictionary(g => g.Key, g => g.Count());
        foreach (var lines in events)
        {
            string? Field(string name) => FieldOf(lines, name);
            var cancelled = cancelAll || Value(Field("STATUS")).Equals("CANCELLED", StringComparison.OrdinalIgnoreCase);
            var (start, timed) = IcsTime(Field("DTSTART"));
            if (start is not { } s) continue;
            var (end, _) = IcsTime(Field("DTEND"));
            var summary = Value(Field("SUMMARY"));
            var title = summary.Length > 0 ? summary : subject;
            var uid = Value(Field("UID"));
            // The UID stays the same when the invitation is moved or cancelled (RFC 5545): it is the key, without the time.
            // One occurrence of a series (RECURRENCE-ID: the start it had in the series, unchanged when it moves) or one of
            // several events written under the same UID: the UID and that start, else they would merge into one event.
            var occurrence = IcsTime(Field("RECURRENCE-ID")).When
                ?? (uid.Length > 0 && plainPerUid.GetValueOrDefault(uid) > 1 ? s : null);
            var key = Hash("ics|" + (uid.Length > 0
                ? uid + (occurrence is { } o ? "|" + o.ToString("s", CultureInfo.InvariantCulture) : "")
                : title + "|" + s.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            var oldKey = Hash("ics|" + (uid.Length > 0 ? uid : title) + "|" + s.ToString("s", CultureInfo.InvariantCulture));
            var e = end;
            // An all-day DTEND is the day after the last one.
            if (!timed && e is { } ad) e = ad.AddDays(-1);
            yield return new Booking(key, Clean(title), Autre, s.Date, e is { } ed && ed.Date > s.Date ? ed.Date : null,
                timed ? s.Hour : null, timed ? s.Minute : null, Clean(Value(Field("LOCATION"))),
                $"Ajouté depuis un mail reçu le {FrenchDay(received)} {received.Year}.", "", Clean(title), cancelled, oldKey);
        }
    }

    private static readonly TimeZoneInfo Paris = FindParis();

    private static TimeZoneInfo FindParis()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris"); }
        catch (Exception) { return TimeZoneInfo.Local; }
    }

    /// <summary>DTSTART/DTEND: "…:20261205T081200Z" (UTC → Paris), "…;TZID=…:20261205T081200" (as written),
    /// "…;VALUE=DATE:20261205" (all day).</summary>
    private static (DateTime? When, bool Timed) IcsTime(string? line)
    {
        if (line is null) return (null, false);
        var v = line[(line.IndexOf(':') + 1)..].Trim();
        if (DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return (day, false);
        var utc = v.EndsWith('Z');
        if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return (null, false);
        return (utc ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t, DateTimeKind.Utc), Paris) : t, true);
    }

    private static string Unescape(string s) => s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\").Trim();

    private static string Clean(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    private static string Hash(string s) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..32].ToLowerInvariant();
}
