using System.Globalization;
using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>The sketch sessions (SketchSession) and the pictures each one showed (SketchShot: when, in which order).
/// Same tables on the phone (data/Sketches.kt), synchronised.</summary>
public sealed class SketchRepository
{
    private readonly SqliteConnectionFactory _factory;

    public SketchRepository(SqliteConnectionFactory factory) => _factory = factory;

    private T With<T>(string sql, Func<SqliteCommand, T> run, params (string Name, object? Value)[] values)
    {
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return run(cmd);
    }

    private static DateTime Date(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTime.MinValue;

    public SketchSession Start(int seconds, string boards, DateTime? now = null)
    {
        var session = new SketchSession { CreatedAt = now ?? DateTime.Now, Seconds = seconds, Boards = boards };
        session.Id = With("INSERT INTO SketchSession (CreatedAt, Seconds, Boards) VALUES ($at, $seconds, $boards); SELECT last_insert_rowid();",
            cmd => Convert.ToInt32((long)cmd.ExecuteScalar()!), ("$at", session.CreatedAt.ToString("O")), ("$seconds", seconds), ("$boards", boards));
        return session;
    }

    /// <summary>A picture came on screen: written at once, so a session cut short still counts what was seen.</summary>
    public void Seen(int sessionId, int imageId, int position, DateTime? now = null) =>
        With("INSERT INTO SketchShot (SessionId, ImageId, Position, SeenAt) VALUES ($s, $i, $p, $at);", cmd => cmd.ExecuteNonQuery(),
            ("$s", sessionId), ("$i", imageId), ("$p", position), ("$at", (now ?? DateTime.Now).ToString("O")));

    /// <summary>When each picture was last shown in a session (those never shown are not in it).</summary>
    public Dictionary<int, DateTime> LastSeen() => With("SELECT ImageId, MAX(SeenAt) FROM SketchShot GROUP BY ImageId;", cmd =>
    {
        var seen = new Dictionary<int, DateTime>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) seen[r.GetInt32(0)] = Date(r.GetString(1));
        return seen;
    });

    /// <summary>The sessions in use (not in the bin), the latest first.</summary>
    public IReadOnlyList<SketchSession> GetAll() =>
        With("SELECT Id, CreatedAt, Seconds, Boards, SheetPath FROM SketchSession WHERE DeletedAt IS NULL ORDER BY CreatedAt DESC, Id DESC;", cmd =>
        {
            var all = new List<SketchSession>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                all.Add(new SketchSession
                {
                    Id = r.GetInt32(0), CreatedAt = Date(r.GetString(1)), Seconds = r.GetInt32(2), Boards = r.GetString(3),
                    SheetPath = r.IsDBNull(4) ? null : r.GetString(4),
                });
            return all;
        });

    /// <summary>The pictures of every session, in the order shown (their RefImage ids).</summary>
    public ILookup<int, int> Images() => With("SELECT SessionId, ImageId FROM SketchShot ORDER BY SessionId, Position, Id;", cmd =>
    {
        var all = new List<(int Session, int Image)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) all.Add((r.GetInt32(0), r.GetInt32(1)));
        return all.ToLookup(x => x.Session, x => x.Image);
    });

    public void SetSheet(int sessionId, string? path) =>
        With("UPDATE SketchSession SET SheetPath = $path WHERE Id = $id;", cmd => cmd.ExecuteNonQuery(), ("$path", path), ("$id", sessionId));
}
