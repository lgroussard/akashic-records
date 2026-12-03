using System.Globalization;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// Reading back a date the app stored as text. The PC writes local times with their offset
/// ("2026-12-03T00:00:00.0000000+01:00", DateTime.ToString("O") of a local time); DateTime.Parse turns such a
/// text into the local time of wherever the PC is NOW, so after a change of time zone (a trip, a clock set to
/// another zone) a journal day written at midnight came back as 18:00 the day before. The phone writes the
/// same texts without an offset.
///
/// AsWritten keeps the date and time as they are written, whatever the zone: the day stays the day. A text
/// with an offset keeps the kind DateTime.Parse gave it (Local, Utc for "Z"), so writing it back with "O"
/// gives the same text as before - only the offset is the current zone's, as it already was.
/// </summary>
public static class StoredDate
{
    public static DateTime AsWritten(string text)
    {
        var parsed = DateTime.Parse(text, CultureInfo.CurrentCulture, DateTimeStyles.RoundtripKind);
        if (parsed.Kind == DateTimeKind.Unspecified) return parsed; // no offset: already as written
        if (!DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var withOffset)) return parsed;
        return DateTime.SpecifyKind(withOffset.DateTime, parsed.Kind == DateTimeKind.Utc ? DateTimeKind.Utc : DateTimeKind.Local);
    }
}
