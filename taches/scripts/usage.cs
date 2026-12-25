#:package Microsoft.Data.Sqlite@10.0.11
#:property PublishAot=false
// usage.cs <akashic.db>: per table, how many rows, how many added in the last 30 and 90 days, and the last one.
// Counts and dates only, never any content; the database is opened read-only.
using Microsoft.Data.Sqlite;
Console.OutputEncoding = System.Text.Encoding.UTF8;
using var c = new SqliteConnection($"Data Source={args[0]};Mode=ReadOnly"); c.Open();
List<string[]> Rows(string sql) {
    using var q = c.CreateCommand(); q.CommandText = sql; using var r = q.ExecuteReader(); var l = new List<string[]>();
    while (r.Read()) l.Add(Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : r.GetValue(i).ToString()!).ToArray());
    return l;
}
string[] preferred = ["CreatedAt", "AddedAt", "ImportedAt", "StartedAt", "PlayedAt", "UpdatedAt", "Date", "EntryDate"];
var lines = new List<(string Table, long Count, long Month, long Quarter, string Last, string By)>();
var empty = new List<string>();
foreach (var t in Rows("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE 'sync_%' AND name NOT LIKE 'Ladder%' AND name NOT IN ('Style', 'SchemaFlag') ORDER BY name").Select(r => r[0])) {
    var count = long.Parse(Rows($"SELECT COUNT(*) FROM \"{t}\"")[0][0]);
    if (count == 0) { empty.Add(t); continue; }
    var columns = Rows($"SELECT name FROM pragma_table_info('{t}')").Select(r => r[0]).ToList();
    var by = preferred.FirstOrDefault(columns.Contains) ?? columns.FirstOrDefault(x => x.EndsWith("At") && x != "DeletedAt") ?? "";
    if (by == "") { lines.Add((t, count, -1, -1, "?", "")); continue; }
    // Dates are ISO texts: they compare as they are. Dates to come (calendar) are left out.
    var now = DateTime.Now; string D(int days) => now.AddDays(-days).ToString("yyyy-MM-dd"); var tomorrow = now.AddDays(1).ToString("yyyy-MM-dd");
    var r = Rows($"SELECT SUM(\"{by}\" >= '{D(30)}' AND \"{by}\" < '{tomorrow}'), SUM(\"{by}\" >= '{D(90)}' AND \"{by}\" < '{tomorrow}'), MAX(CASE WHEN \"{by}\" < '{tomorrow}' THEN \"{by}\" END) FROM \"{t}\"")[0];
    lines.Add((t, count, long.TryParse(r[0], out var m) ? m : 0, long.TryParse(r[1], out var n) ? n : 0, r[2].Length >= 10 ? r[2][..10] : "?", by));
}
Console.WriteLine($"{"Table",-28}{"Lignes",8}{"30 j",7}{"90 j",7}  Dernier");
foreach (var l in lines.OrderByDescending(l => l.Last == "?" ? "" : l.Last).ThenBy(l => l.Table))
    Console.WriteLine($"{l.Table,-28}{l.Count,8}{(l.Month < 0 ? "-" : l.Month),7}{(l.Quarter < 0 ? "-" : l.Quarter),7}  {l.Last} {(l.By == "" ? "" : "(" + l.By + ")")}");
Console.WriteLine("\nVides aujourd'hui (jamais servies, ou vidées) : " + string.Join(", ", empty));
