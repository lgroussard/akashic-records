using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>A ticket (Billet) as the PC shows it: made on the phone or by the hub from a booking mail, read here only.</summary>
public sealed record TicketInfo(int Id, string Title, string FilePath, string Date, int? EventId);

/// <summary>
/// Read side of the Ticket table on the PC (the phone owns the screens): the calendar shows a chip on the events that
/// have tickets and opens their files.
/// </summary>
public sealed class TicketRepository(SqliteConnectionFactory connectionFactory)
{
    /// <summary>The tickets attached to an event, by event id (oldest day first).</summary>
    public Dictionary<int, List<TicketInfo>> ByEvent()
    {
        var byEvent = new Dictionary<int, List<TicketInfo>>();
        try
        {
            using var connection = connectionFactory.CreateOpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id, Title, FilePath, Date, EventId FROM Ticket WHERE EventId IS NOT NULL AND DeletedAt IS NULL ORDER BY Date, Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var t = new TicketInfo(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4));
                if (!byEvent.TryGetValue(t.EventId!.Value, out var list)) byEvent[t.EventId.Value] = list = new();
                list.Add(t);
            }
        }
        catch (SqliteException)
        {
            // A database from before the Ticket table: no tickets.
        }
        return byEvent;
    }

    /// <summary>
    /// A ticket's day once its event was moved here from <paramref name="oldStart"/>..<paramref name="oldLast"/> to
    /// <paramref name="start"/>..<paramref name="last"/>: it moves by as many days, and one inside the old days stays
    /// inside the new ones (the trip shortened: its first day); one dated outside them (the train the day before a
    /// festival) keeps its distance. The phone's TicketStore.followedDate with edited = true.
    /// </summary>
    public static DateTime FollowedDate(DateTime ticket, DateTime oldStart, DateTime oldLast, DateTime start, DateTime last)
    {
        var moved = ticket.AddDays((start.Date - oldStart.Date).Days);
        if (ticket < oldStart || ticket > oldLast) return moved;
        return moved >= start && moved <= last ? moved : start;
    }

    /// <summary>
    /// The tickets of an event just edited here follow it, as on the phone: their days (<see cref="FollowedDate"/>), its
    /// name, and its time for a ticket that had the event's old time (the departure). Returns how many changed.
    /// </summary>
    public int FollowEvent(int eventId, DateTime oldStart, DateTime? oldEnd, int? oldHour, int? oldMinute,
        string title, DateTime start, DateTime? end, int? hour, int? minute)
    {
        DateTime Last(DateTime s, DateTime? e) => e is { } d && d.Date > s.Date ? d.Date : s.Date;
        var changed = 0;
        try
        {
            using var connection = connectionFactory.CreateOpenConnection();
            var rows = new List<(int Id, string Date, int? Hour, int? Minute, string EventTitle)>();
            using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT Id, Date, Hour, Minute, EventTitle FROM Ticket WHERE EventId = $e AND DeletedAt IS NULL;";
                read.Parameters.AddWithValue("$e", eventId);
                using var r = read.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4)));
            }
            var timeChanged = oldHour is not null && (oldHour != hour || (oldMinute ?? 0) != (minute ?? 0));
            foreach (var t in rows)
            {
                var date = t.Date;
                if (DateTime.TryParseExact(t.Date.Length >= 10 ? t.Date[..10] : t.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var day))
                    date = FollowedDate(day, oldStart.Date, Last(oldStart, oldEnd), start.Date, Last(start, end)).ToString("yyyy-MM-dd");
                var (h, m) = (t.Hour, t.Minute);
                if (timeChanged && t.Hour == oldHour && (t.Minute ?? 0) == (oldMinute ?? 0)) (h, m) = (hour, minute);
                if (date == t.Date && h == t.Hour && m == t.Minute && t.EventTitle == title) continue;
                using var write = connection.CreateCommand();
                write.CommandText = "UPDATE Ticket SET Date = $d, Hour = $h, Minute = $m, EventTitle = $t WHERE Id = $id;";
                write.Parameters.AddWithValue("$d", date);
                write.Parameters.AddWithValue("$h", (object?)h ?? DBNull.Value);
                write.Parameters.AddWithValue("$m", (object?)m ?? DBNull.Value);
                write.Parameters.AddWithValue("$t", title);
                write.Parameters.AddWithValue("$id", t.Id);
                write.ExecuteNonQuery();
                changed++;
            }
        }
        catch (SqliteException)
        {
            // A database from before the Ticket table: no tickets.
        }
        return changed;
    }
}
