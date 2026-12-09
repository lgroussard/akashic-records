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
}
