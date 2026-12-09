using System.Security.Cryptography;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// « Déjà dans les Archives ? »: the content fingerprints (SHA-256) of the photos in the Archives (not those in the
/// Corbeille), so an import skips a picture already there, whatever its name. Built once per import: the sync's own
/// fingerprint of a file is used when it has one, the others are read once. The phone has the same check
/// (archives/ArchiveDuplicates.kt).
/// </summary>
public sealed class ArchiveDuplicates
{
    private readonly HashSet<string> _hashes = new(StringComparer.OrdinalIgnoreCase);

    public ArchiveDuplicates(SqliteConnectionFactory connectionFactory)
    {
        var paths = new List<string>();
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var connection = connectionFactory.CreateOpenConnection())
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT ImagePath FROM Photo WHERE DeletedAt IS NULL";
                using var reader = command.ExecuteReader();
                while (reader.Read()) paths.Add(reader.GetString(0));
            }
            // In a profile slot the files are stored encrypted: their own content is read instead.
            if (!AppPaths.InSlot)
            {
                try
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT Path, Hash FROM sync_file WHERE Path LIKE 'media/archive/%'";
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) known[reader.GetString(0)] = reader.GetString(1);
                }
                catch (Microsoft.Data.Sqlite.SqliteException) { } // no sync yet: no table
            }
        }

        foreach (var path in paths)
        {
            if (known.TryGetValue(path.Replace('\\', '/'), out var hash)) { _hashes.Add(hash); continue; }
            try
            {
                var full = MediaStorage.ResolveFullPath(path);
                if (!DataFiles.Exists(full)) continue;
                using var stream = DataFiles.OpenRead(full);
                _hashes.Add(Convert.ToHexStringLower(SHA256.HashData(stream)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The fingerprint of a file about to be imported (its plain content).</summary>
    public static string HashOf(string sourceFilePath)
    {
        using var stream = File.OpenRead(sourceFilePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public bool Contains(string hash) => _hashes.Contains(hash);

    /// <summary>After an import: the same picture twice in one batch is kept once.</summary>
    public void Add(string hash) => _hashes.Add(hash);
}
