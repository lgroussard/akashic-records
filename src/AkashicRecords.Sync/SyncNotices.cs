using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Sync;

/// <summary>
/// One thing the sync did that the user should know about, kept in the synchronised table `SyncNotice` so that every
/// device lists it (the one whose version lost learns it too), and « Lu, effacer » on one clears it everywhere:
///  - "conflict": the same field changed on two devices; `KeptValue` is what the item holds, `LostValue` the other version;
///  - "lost": a change made on one device went with its parent, deleted on the other one (`LostValue`, no kept value);
///  - "revived": deleted on one device (`LostDevice`) and edited on another (`KeptDevice`): kept;
///  - "conflict-group": a conflict on fields that move together (a poem's Text and RichContent). `Field` is the first
///    of the group and each value holds the whole group of its version (<see cref="SyncNotices.Pack"/>): the plain text
///    first, so the card (and an older app, which shows it as an ordinary conflict without « Utiliser celle-ci ») reads
///    it as text, then the other fields after <see cref="SyncNotices.GroupMark"/> as a small JSON object.
/// Devices are hub device ids (or, in a profile slot, the device labels the slot's store carries).
/// </summary>
public sealed record SyncNotice(long Id, string Kind, string EntityType, string EntitySyncId, string Label, string Field,
    string? KeptValue, string? LostValue, string KeptDevice, string LostDevice, string CreatedAt);

/// <summary>A received row this database refused (`sync_failed`), tried again at each pull.</summary>
public sealed record SyncFailure(long Id, string EntityType, string SyncId, string? Payload, string Device, string Error, string CreatedAt);

/// <summary>
/// What the sync screens read and do around the engine, without touching how it applies rows: the notices
/// (<see cref="SyncNotice"/>), the rows refused, the time of the last successful sync and the « wait before sending » hold,
/// both kept in `sync_state` of the database being synchronised (so a profile slot keeps its own, inside the slot).
/// The phone has the same in android/.../sync/SyncNotices.kt: change both together.
/// </summary>
public static class SyncNotices
{
    public const string Table = "SyncNotice";

    /// <summary>The table, as SchemaInitializer creates it (and the phone's Room entity SyncNoticeRow).</summary>
    public const string CreateSql = """
        CREATE TABLE IF NOT EXISTS SyncNotice (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Kind TEXT NOT NULL DEFAULT '',
            EntityType TEXT NOT NULL DEFAULT '',
            EntitySyncId TEXT NOT NULL DEFAULT '',
            Label TEXT NOT NULL DEFAULT '',
            Field TEXT NOT NULL DEFAULT '',
            KeptValue TEXT,
            LostValue TEXT,
            KeptDevice TEXT NOT NULL DEFAULT '',
            LostDevice TEXT NOT NULL DEFAULT '',
            CreatedAt TEXT NOT NULL DEFAULT ''
        )
        """;

    /// <summary>A conflict on a group of fields (see <see cref="Pack"/>). An older app does not know this kind: it shows
    /// the card as a conflict without the button, so it never writes the packed value into the item.</summary>
    public const string GroupKind = "conflict-group";

    /// <summary>Between the plain text of a packed group and the JSON of its other fields: a new line and an invisible
    /// separator (U+2063), which nobody types.</summary>
    public const string GroupMark = "\n⁣";

    private static readonly JsonSerializerOptions PackJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One version of a group of fields as one value: the first field as text, then <see cref="GroupMark"/>
    /// and the other fields as JSON (« Le vent… », the mark, « {"RichContent":"&lt;FlowDocument…"} »). Same format on the phone.</summary>
    public static string Pack(IReadOnlyList<string> group, Func<string, object?> valueOf)
    {
        var rest = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var f in group.Skip(1)) rest[f] = valueOf(f) is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
        var first = valueOf(group[0]) is { } t ? Convert.ToString(t, CultureInfo.InvariantCulture) : null;
        return (first ?? "") + GroupMark + JsonSerializer.Serialize(rest, PackJson);
    }

    /// <summary>A packed group back as its fields (the first one under its name too), or null when the value is plain text.</summary>
    public static Dictionary<string, string?>? Unpack(string? value, IReadOnlyList<string> group)
    {
        if (value is null || group.Count == 0) return null;
        var at = value.LastIndexOf(GroupMark, StringComparison.Ordinal);
        if (at < 0) return null;
        try
        {
            var rest = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(value[(at + GroupMark.Length)..]);
            if (rest is null) return null;
            var fields = new Dictionary<string, string?>(StringComparer.Ordinal) { [group[0]] = value[..at] };
            foreach (var (k, v) in rest)
            {
                if (v.ValueKind == JsonValueKind.String) fields[k] = v.GetString();
                else if (v.ValueKind == JsonValueKind.Null) fields[k] = null;
                else return null;
            }
            return fields;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>What a card shows of a value: the plain text of a packed group, the value itself otherwise.</summary>
    public static string Shown(string? value)
    {
        if (value is null) return "";
        var at = value.LastIndexOf(GroupMark, StringComparison.Ordinal);
        return at >= 0 && value.AsSpan(at + GroupMark.Length).StartsWith("{") ? value[..at] : value;
    }

    private static SqliteConnection Open(string dbPath) => SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));

    private static bool HasTable(SqliteConnection db, string name)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n";
        cmd.Parameters.AddWithValue("$n", name);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static bool HasColumn(SqliteConnection db, string table, string column)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $c";
        cmd.Parameters.AddWithValue("$c", column);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static int Exec(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ notices

    /// <summary>
    /// Turns what the engine just wrote down into notices: the versions it set aside (`sync_conflict`, local to this
    /// device) move to `SyncNotice`, and each item kept by edit-beats-delete gets one. Returns how many were added
    /// (they go to the hub with the next run). Does nothing on a database without the table (older schema).
    /// </summary>
    public static int Publish(string dbPath, string ownDevice, IReadOnlyList<SyncRevived> revived)
    {
        using var db = Open(dbPath);
        if (!HasTable(db, Table)) return 0;
        using var tx = db.BeginTransaction();
        var added = 0;
        // Items kept by edit-beats-delete that the engine wrote down itself (field '', SyncEngine.Revived): they come from
        // the table, the same ones in `revived` are not added twice.
        var durable = new HashSet<(string, string)>();
        if (HasTable(db, "sync_conflict"))
        {
            // lost_device = "cet appareil": this device's text was not kept (the other device's won, or its change went
            // with a parent deleted elsewhere: no kept value then).
            // kept_device (newer engines): whose version was kept then, named on the card.
            var kept = HasColumn(db, "sync_conflict", "kept_device") ? "COALESCE(kept_device, '')" : "''";
            using (var q = db.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT entity_type, sync_id FROM sync_conflict WHERE field = ''";
                using var r = q.ExecuteReader();
                while (r.Read()) durable.Add((r.GetString(0), r.GetString(1)));
            }
            added += Exec(db, tx, $"""
                INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptDevice, LostDevice, CreatedAt)
                SELECT 'revived', entity_type, sync_id, label, '',
                       CASE WHEN lost_device = 'cet appareil' THEN {kept} ELSE $own END,
                       CASE WHEN lost_device = 'cet appareil' THEN $own ELSE lost_device END,
                       created_at
                FROM sync_conflict WHERE field = '' ORDER BY id
                """, ("$own", ownDevice));
            added += Exec(db, tx, $"""
                INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptValue, LostValue, KeptDevice, LostDevice, CreatedAt)
                SELECT CASE WHEN kept_value IS NULL AND lost_device = 'cet appareil' THEN 'lost'
                            WHEN instr(lost_value, $mark) > 0 AND instr(kept_value, $mark) > 0 THEN 'conflict-group'
                            ELSE 'conflict' END,
                       entity_type, sync_id, label, field, kept_value, lost_value,
                       CASE WHEN lost_device = 'cet appareil' THEN {kept} ELSE $own END,
                       CASE WHEN lost_device = 'cet appareil' THEN $own ELSE lost_device END,
                       created_at
                FROM sync_conflict WHERE field <> '' ORDER BY id
                """, ("$own", ownDevice), ("$mark", GroupMark));
            Exec(db, tx, "DELETE FROM sync_conflict");
        }
        foreach (var r in revived)
        {
            if (durable.Contains((r.EntityType, r.SyncId))) continue;
            added += Exec(db, tx, """
                INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptDevice, LostDevice, CreatedAt)
                VALUES ('revived', $t, $s, $l, '', $kept, $lost, $at)
                """, ("$t", r.EntityType), ("$s", r.SyncId), ("$l", r.Label),
                ("$kept", r.DeletedHere ? r.Device : ownDevice), ("$lost", r.DeletedHere ? ownDevice : r.Device), ("$at", Now()));
        }
        tx.Commit();
        return added;
    }

    /// <summary>Newest first.</summary>
    public static List<SyncNotice> List(string dbPath)
    {
        var list = new List<SyncNotice>();
        if (!File.Exists(dbPath)) return list;
        using var db = Open(dbPath);
        if (!HasTable(db, Table)) return list;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id, Kind, EntityType, EntitySyncId, Label, Field, KeptValue, LostValue, KeptDevice, LostDevice, CreatedAt FROM SyncNotice ORDER BY CreatedAt DESC, Id DESC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SyncNotice(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10)));
        return list;
    }

    /// <summary>« Lu, effacer »: the notice goes, here and (with the next run) on the other devices.</summary>
    public static void Dismiss(string dbPath, long id)
    {
        using var db = Open(dbPath);
        if (HasTable(db, Table)) Exec(db, null, "DELETE FROM SyncNotice WHERE Id = $id", ("$id", id));
    }

    /// <summary>The table definition of an entity type (null when not synchronised).</summary>
    private static SyncTable? Def(string entityType) => AkashicCatalog.Tables.FirstOrDefault(t => t.EntityType == entityType);

    /// <summary>
    /// True when « Utiliser celle-ci » can put the other version back: a conflict on a plain field (not a link to
    /// another item, whose value means nothing on another device). For fields that move together (a poem's Text and
    /// RichContent) a "conflict-group" notice carries the whole group and puts it all back; an older "conflict" notice
    /// only has the first field's plain text, which goes back alone (the others emptied), as before.
    /// </summary>
    public static bool CanUse(SyncNotice n)
    {
        if (n.Kind is not ("conflict" or GroupKind) || n.EntitySyncId.Length == 0 || n.Field.Length == 0) return false;
        if (Def(n.EntityType) is not { } def) return false;
        if (def.Refs.ContainsKey(n.Field) || def.KindRefs.Any(k => k.IdColumn == n.Field || k.KindColumn == n.Field)) return false;
        var group = def.FieldGroups.FirstOrDefault(g => g.Contains(n.Field));
        if (n.Kind == GroupKind) return group is not null && group[0] == n.Field && Unpack(n.LostValue, group) is not null;
        return group is null || group[0] == n.Field;
    }

    /// <summary>
    /// « Utiliser celle-ci »: the version set aside goes into the item, as an ordinary edit made here (so the next run
    /// sends it to the other devices), and the notice now shows the two versions the other way round (each still under the device that wrote it). False when the
    /// item is no longer here.
    /// </summary>
    public static bool Use(string dbPath, SyncNotice n, string ownDevice)
    {
        if (!CanUse(n) || Def(n.EntityType) is not { } def) return false;
        using var db = Open(dbPath);
        using var tx = db.BeginTransaction();
        long? localId;
        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT local_id FROM sync_map WHERE entity_type = $t AND sync_id = $s AND deleted = 0";
            cmd.Parameters.AddWithValue("$t", n.EntityType);
            cmd.Parameters.AddWithValue("$s", n.EntitySyncId);
            localId = cmd.ExecuteScalar() is long l ? l : null;
        }
        if (localId is null) return false;
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT name FROM pragma_table_info('{def.Table}')";
            using var r = cmd.ExecuteReader();
            while (r.Read()) columns.Add(r.GetString(0));
        }
        if (!columns.Contains(n.Field)) return false;
        var group = def.FieldGroups.FirstOrDefault(g => g.Contains(n.Field)) ?? [];
        var sets = new List<string>();
        var args = new List<(string Name, object? Value)>();
        if (n.Kind == GroupKind && Unpack(n.LostValue, group) is { } whole)
        {
            // The whole version set aside: each field of the group as it was (a poem keeps its bold and italics).
            foreach (var f in group.Where(columns.Contains))
            {
                sets.Add($"\"{f}\" = $v{args.Count}");
                args.Add(($"$v{args.Count}", whole.TryGetValue(f, out var v) ? v ?? "" : ""));
            }
        }
        else
        {
            sets.Add($"\"{n.Field}\" = $v0");
            args.Add(("$v0", n.LostValue));
            // An older notice only kept the plain text: the other fields of its group (formatted text) belonged to the
            // version kept and are emptied, the plain text is the truth.
            foreach (var other in group)
                if (other != n.Field && columns.Contains(other)) sets.Add($"\"{other}\" = ''");
        }
        args.Add(("$id", localId));
        if (Exec(db, tx, $"UPDATE \"{def.Table}\" SET {string.Join(", ", sets)} WHERE rowid = $id", [.. args]) == 0) return false;
        Exec(db, tx, "UPDATE SyncNotice SET KeptValue = $k, LostValue = $l, KeptDevice = $kd, LostDevice = $ld WHERE Id = $id",
            ("$k", n.LostValue), ("$l", n.KeptValue), ("$kd", n.LostDevice), ("$ld", n.KeptDevice), ("$id", n.Id));
        tx.Commit();
        return true;
    }

    // ------------------------------------------------------------------ rows refused

    public static List<SyncFailure> Failures(string dbPath)
    {
        var list = new List<SyncFailure>();
        if (!File.Exists(dbPath)) return list;
        using var db = Open(dbPath);
        if (!HasTable(db, "sync_failed")) return list;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, entity_type, sync_id, payload, device, error, created_at FROM sync_failed ORDER BY id DESC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SyncFailure(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetString(6)));
        return list;
    }

    /// <summary>« Ne pas appliquer »: this change is given up on this device (the item stays as it is here).</summary>
    public static void DropFailure(string dbPath, long id)
    {
        using var db = Open(dbPath);
        if (HasTable(db, "sync_failed")) Exec(db, null, "DELETE FROM sync_failed WHERE id = $id", ("$id", id));
    }

    /// <summary>A refused row in plain words, never the database's own text: what it is and, as far as can be told, why.</summary>
    public static string Describe(string dbPath, SyncFailure f)
    {
        var kind = AkashicCatalog.FrenchName(f.EntityType);
        var def = Def(f.EntityType);
        Dictionary<string, JsonElement>? payload = null;
        try { if (f.Payload is not null) payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(f.Payload); }
        catch (JsonException) { }
        string? label = payload is null ? null : LabelOf(payload);
        string? parent = null;
        if (payload is not null && def is not null && f.Error.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var db = Open(dbPath);
                foreach (var (column, target) in def.Refs)
                {
                    if (!payload.TryGetValue(column, out var v) || v.ValueKind != JsonValueKind.String) continue;
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = "SELECT deleted FROM sync_map WHERE entity_type = $t AND sync_id = $s";
                    cmd.Parameters.AddWithValue("$t", target);
                    cmd.Parameters.AddWithValue("$s", v.GetString());
                    if (cmd.ExecuteScalar() is not long deleted || deleted != 0) { parent = AkashicCatalog.FrenchName(target); break; }
                }
            }
            catch (SqliteException) { }
        }
        var what = string.IsNullOrWhiteSpace(label) ? kind : $"{kind} « {label} »";
        if (f.Payload is null) return $"{what} : la suppression venue d'un autre appareil n'a pas pu être faite ici.";
        var why = f.Error switch
        {
            _ when parent is not null => $"l'élément auquel il se rattache ({parent.ToLowerInvariant()}) a été supprimé ici",
            var e when e.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase) => "l'élément auquel il se rattache n'existe pas ici",
            var e when e.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) => "un élément semblable existe déjà ici",
            var e when e.Contains("NOT NULL", StringComparison.OrdinalIgnoreCase) => "il lui manque une information obligatoire",
            var e when e.Contains("CHECK", StringComparison.OrdinalIgnoreCase) => "une de ses valeurs n'est pas acceptée ici",
            _ => "la base de cet appareil l'a refusé",
        };
        return $"{what} : le changement venu d'un autre appareil n'a pas pu être appliqué ici, car {why}.";
    }

    private static string? LabelOf(Dictionary<string, JsonElement> row)
    {
        foreach (var c in new[] { "Title", "Name", "Text", "EntryDate", "Date" })
        {
            if (!row.TryGetValue(c, out var v) || v.ValueKind != JsonValueKind.String) continue;
            var s = v.GetString()!.Trim();
            if (s.Length == 0) continue;
            return s.Length > 50 ? s[..50] + "…" : s;
        }
        return null;
    }

    // ------------------------------------------------------------------ state kept beside the cursor

    public static string? GetState(string dbPath, string key)
    {
        if (!File.Exists(dbPath)) return null;
        try
        {
            using var db = Open(dbPath);
            if (!HasTable(db, "sync_state")) return null;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT value FROM sync_state WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
        catch (SqliteException) { return null; }
    }

    /// <summary>Writes (or, with null, removes) one value of `sync_state`.</summary>
    public static void SetState(string dbPath, string key, string? value)
    {
        using var db = Open(dbPath);
        Exec(db, null, "CREATE TABLE IF NOT EXISTS sync_state(key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        if (value is null) Exec(db, null, "DELETE FROM sync_state WHERE key = $k", ("$k", key));
        else Exec(db, null, "INSERT INTO sync_state(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value));
    }

    /// <summary>When this database last synchronised without an error (local time), or null.</summary>
    public static DateTime? LastSuccess(string dbPath) =>
        GetState(dbPath, "last_success") is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    public static void SetLastSuccess(string dbPath, DateTime at) =>
        SetState(dbPath, "last_success", at.ToString("o", CultureInfo.InvariantCulture));

    /// <summary>A stored local time (« yyyy-MM-dd HH:mm:ss ») read as « il y a 3 h »; the text itself when it does not parse.</summary>
    public static string When(string stored) =>
        DateTime.TryParseExact(stored, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? Relative(at, DateTime.Now) : stored;

    /// <summary>« Il y a 2 min », « il y a 3 h », « hier à 14:03 », « le 28/11 à 09:12 ».</summary>
    public static string Relative(DateTime at, DateTime now)
    {
        var span = now - at;
        if (span < TimeSpan.FromMinutes(1)) return "à l'instant";
        if (span < TimeSpan.FromHours(1)) return $"il y a {(int)span.TotalMinutes} min";
        if (at.Date == now.Date) return $"il y a {(int)span.TotalHours} h";
        if (at.Date == now.Date.AddDays(-1)) return $"hier à {at:HH:mm}";
        if (span < TimeSpan.FromDays(7)) return $"{at.ToString("dddd", CultureInfo.GetCultureInfo("fr-FR"))} à {at:HH:mm}";
        return $"le {at:dd/MM} à {at:HH:mm}";
    }

    /// <summary>French items whose name is feminine (« Recette … supprimée »); the others agree in the masculine.</summary>
    public static bool IsFeminine(string entityType) => entityType is "Recipe" or "Photo" or "Artwork" or "Observation" or "QuickNote"
        or "ProjectTask" or "TransitionStep" or "Mood" or "Playlist" or "ArtworkEvaluation" or "RefImage" or "RefBoard" or "Reference"
        or "BudgetTransaction" or "BudgetCategory" or "BudgetPlanLine" or "BudgetRule" or "Transition" or "JournalPhoto" or "TrackMood"
        or "WishItem" or "Inspiration" or "LearnCard" or "MusicListen" or "SketchSession" or "SketchShot" or "BlindTestGame" or "Contact";

    /// <summary>A field's name for the reader (« texte », « étapes »…), the column itself when not known.</summary>
    public static string FieldName(string field) => field switch
    {
        "Text" => "texte", "Title" => "titre", "Notes" => "notes", "Address" => "adresse", "Phone" => "téléphone", "Ingredients" => "ingrédients",
        "Instructions" => "étapes", "Tags" => "étiquettes", "Category" => "catégorie", "Servings" => "portions", "VersionName" => "nom de la version",
        "Name" => "nom", "Description" => "description", "Content" => "contenu", "Summary" => "résumé",
        "Comment" => "commentaire", "Rating" => "note", "Status" => "état", "Date" => "date", "Amount" => "montant",
        _ => field,
    };

    /// <summary>« Recette « Houmous » », or the kind alone for an item without a title (a journal day keeps its date).</summary>
    public static string What(string entityType, string label)
    {
        var kind = AkashicCatalog.FrenchName(entityType);
        if (label.Length > 10 && label[4] == '-' && label[7] == '-') label = label[..10];
        return string.IsNullOrWhiteSpace(label) || label == entityType ? kind : $"{kind} « {label} »";
    }

    /// <summary>The one line said once when edit-beats-delete kept an item:
    /// « Recette « Houmous » supprimée sur ce PC mais modifiée sur Téléphone : gardée. »</summary>
    public static string RevivedLine(SyncNotice n, Func<string, string> nameOf)
    {
        var e = IsFeminine(n.EntityType) ? "e" : "";
        return $"{What(n.EntityType, n.Label)} supprimé{e} sur {nameOf(n.LostDevice)} mais modifié{e} sur {nameOf(n.KeptDevice)} : gardé{e}.";
    }

    /// <summary>A device id (or a slot's device label) as a name: the one the hub knows, « ce PC » / « ce téléphone » for
    /// this device, the label itself in a slot, « un autre appareil » when nothing is known.</summary>
    public static string DeviceName(string device, string ownDevice, string ownName, IReadOnlyDictionary<string, string> known)
    {
        if (device.Length == 0) return "un autre appareil";
        if (device == ownDevice) return ownName;
        if (known.TryGetValue(device, out var name) && name.Length > 0) return name;
        return Guid.TryParse(device, out _) || device == "?" ? "un autre appareil" : device;
    }
}
