using System.Globalization;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>The times each recipe was cooked (CookLog, written by the phone's cooking mode and synchronised): read only
/// on the PC, for « Cuisinée 3× · 14 nov. » and for the dishes of the week (what was not cooked lately comes up more).</summary>
public sealed class CookLogRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public CookLogRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <summary>Every cooking date, by recipe id, latest first.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<DateTime>> ByRecipe()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT RecipeId, CookedAt FROM CookLog ORDER BY CookedAt DESC;";
        var map = new Dictionary<int, List<DateTime>>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!DateTime.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var id = reader.GetInt32(0);
            if (!map.TryGetValue(id, out var list)) map[id] = list = new List<DateTime>();
            list.Add(at);
        }
        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<DateTime>)kv.Value);
    }

    /// <summary>« Cuisinée 3× · 14 nov. » (« 14 nov. 2025 » another year) or « Jamais testée », as the phone writes it
    /// (CookStats.cardLine).</summary>
    public static string Summary(IReadOnlyList<DateTime>? cooked) =>
        cooked is not { Count: > 0 } ? "Jamais testée"
        : $"Cuisinée {cooked.Count}× · {cooked[0].ToString(cooked[0].Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.GetCultureInfo("fr-FR"))}";

    /// <summary>« Je l'ai faite »: one time cooked now, with no time counted (the same row the phone's « C'est prêt ! »
    /// writes, Minutes = 0). Synchronised like the phone's rows.</summary>
    public void Add(int recipeId, DateTime cookedAt)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO CookLog (RecipeId, CookedAt, Minutes, CreatedAt) VALUES ($recipe, $at, 0, $created);";
        command.Parameters.AddWithValue("$recipe", recipeId);
        // The phone's shape (« 2026-12-09T19:30:00.0000000 », local time, no offset), which both sides read.
        command.Parameters.AddWithValue("$at", cookedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$created", DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }
}
