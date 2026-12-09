namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>One value of the user's « Personnalisation » of the Nouveau look (docs/look-tweaks/SPEC.md).</summary>
public sealed record LookTweak(string Scope, string Mode, string Key, string Value);

/// <summary>The LookTweak table: one value per scope / mode / key (the sync matches rows on those three).</summary>
public sealed class LookTweakRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public LookTweakRepository(SqliteConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public IReadOnlyList<LookTweak> GetAll()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Scope, Mode, Key, Value FROM LookTweak ORDER BY Id;";
        var results = new List<LookTweak>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(new LookTweak(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        return results;
    }

    /// <summary>Writes the given values for <paramref name="scope"/> (a null value deletes that key), in one transaction.</summary>
    public void Save(string scope, IEnumerable<(string Mode, string Key, string? Value)> values)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var transaction = connection.BeginTransaction();
        var now = DateTime.Now.ToString("O");
        foreach (var (mode, key, value) in values)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$scope", scope);
            command.Parameters.AddWithValue("$mode", mode);
            command.Parameters.AddWithValue("$key", key);
            if (value is null)
            {
                command.CommandText = "DELETE FROM LookTweak WHERE Scope = $scope AND Mode = $mode AND Key = $key;";
                command.ExecuteNonQuery();
                continue;
            }
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$now", now);
            command.CommandText = "UPDATE LookTweak SET Value = $value, UpdatedAt = $now WHERE Scope = $scope AND Mode = $mode AND Key = $key AND Value <> $value;";
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO LookTweak (Scope, Mode, Key, Value, CreatedAt, UpdatedAt) SELECT $scope, $mode, $key, $value, $now, $now " +
                                  "WHERE NOT EXISTS (SELECT 1 FROM LookTweak WHERE Scope = $scope AND Mode = $mode AND Key = $key);";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>« Revenir à l'origine » for one scope (null = every scope: « Tout remettre à l'origine »). The whole app's
    /// scope keeps its section icons (« nav|… » keys, docs/look-tweaks/SPEC.md §7.2): only « Tout remettre » removes them.</summary>
    public void Clear(string? scope)
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = scope is null ? "DELETE FROM LookTweak;"
            : scope == "*" ? "DELETE FROM LookTweak WHERE Scope = $scope AND Key NOT LIKE 'nav|%';"
            : "DELETE FROM LookTweak WHERE Scope = $scope;";
        if (scope is not null) command.Parameters.AddWithValue("$scope", scope);
        command.ExecuteNonQuery();
    }
}
