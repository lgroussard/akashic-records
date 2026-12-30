using System.Globalization;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// The Ladder tables (LadderGame, LadderStage, LadderTool, LadderShot; same columns as the phone's Room tables).
/// Profile slot only: every write refuses to run outside one, and the pictures are stored with
/// <see cref="StorePicture"/> (keyed, encrypted, sent to the slot's store like any slot file).
/// </summary>
public sealed class LadderRepository
{
    /// <summary>Where the game's pictures go (relative path, keyed in the slot).</summary>
    public const string Folder = @"media\ladder\";

    private readonly SqliteConnectionFactory _factory;

    public LadderRepository(SqliteConnectionFactory factory) => _factory = factory;

    private static void Guard()
    {
        if (!AppPaths.InSlot) throw new InvalidOperationException("Indisponible ici.");
    }

    private static string Now() => DateTime.Now.ToString("O");

    private static DateTime Date(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.MinValue;

    // ------------------------------------------------------------------ games

    private static LadderGame ReadGame(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0), Subject = r.GetString(1), ToolTheme = r.GetString(2), Currency = r.GetString(3), State = r.GetString(4),
        IsCurrent = r.GetInt64(5) != 0, CreatedAt = Date(r.GetString(6)), UpdatedAt = Date(r.GetString(7)),
    };

    private const string GameColumns = "Id, Subject, ToolTheme, Currency, State, IsCurrent, CreatedAt, UpdatedAt";

    // The other games (« La conquête »…) keep theirs in the same table: the start of their state (GameState) tells them
    // apart, and each kind has its current game. $kind = "" for the 15 floors.
    private const string OfKind = "CASE WHEN $kind = '' THEN substr(State, 1, 9) <> '" + GameState.Start + "' ELSE instr(State, '" + GameState.Start + "' || $kind || '\"') = 1 END";

    /// <summary>The 15-floor game being played (the newest current one), or null.</summary>
    public LadderGame? Current() => Current("");

    /// <summary>The conquest being played, or null.</summary>
    public LadderGame? CurrentConquest() => Current(ConquestRun.Kind);

    /// <summary>The game of a kind (GameState.Kind) being played, or null.</summary>
    public LadderGame? Current(string kind)
    {
        if (!AppPaths.InSlot) return null;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {GameColumns} FROM LadderGame WHERE IsCurrent = 1 AND {OfKind} ORDER BY CreatedAt DESC, Id DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$kind", kind);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadGame(r) : null;
    }

    public List<LadderGame> Games()
    {
        var list = new List<LadderGame>();
        if (!AppPaths.InSlot) return list;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {GameColumns} FROM LadderGame ORDER BY CreatedAt DESC, Id DESC;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadGame(r));
        return list;
    }

    public LadderGame? Game(int id)
    {
        if (!AppPaths.InSlot) return null;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {GameColumns} FROM LadderGame WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadGame(r) : null;
    }

    /// <summary>A new game becomes the current one (the others stay, for their pictures). Returns its id.</summary>
    public int StartGame(string subject, string toolTheme, string currency, LadderState state) =>
        Start(subject, toolTheme, currency, state.ToJson(), "");

    /// <summary>A new conquest becomes the current one of its kind. Returns its id.</summary>
    public int StartConquest(string subject, ConquestRun run) => StartOfKind(subject, run.ToJson());

    /// <summary>A new game whose state says its kind (GameState) becomes the current one of that kind. Returns its id.</summary>
    public int StartOfKind(string subject, string state) => Start(subject, "", "", state, GameState.Kind(state));

    /// <summary>Writes a conquest's state, unless the stored one is further (played on the other device); false then.</summary>
    public bool SaveConquest(int gameId, ConquestRun run)
    {
        if (ConquestRun.FromJson(Game(gameId)?.State) is { } there && ConquestRun.IsAhead(there, run)) return false;
        SaveOfKind(gameId, run.ToJson());
        return true;
    }

    /// <summary>Writes the state of a game of another kind, as given.</summary>
    public void SaveOfKind(int gameId, string state)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderGame SET State = $st, UpdatedAt = $u WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$st", state);
        cmd.Parameters.AddWithValue("$u", Now());
        cmd.Parameters.AddWithValue("$id", gameId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The coins, common to the games that give some: counted from every game, so two devices always agree.</summary>
    public int Coins() => Games().Sum(g => GameState.Coins(g.State));

    /// <summary>The common collection: every picture won and still there, whatever the game (the 15 floors' reached ones too),
    /// without those a game took out (sold, stolen), and those of a conquest or a sale got later (special sale, ransom, break-in).</summary>
    public List<CollectedPicture> Collection()
    {
        var games = Games();
        var gone = games.SelectMany(g => GameState.Gone(g.State)).ToHashSet(StringComparer.Ordinal);
        var found = games.SelectMany(g => GameState.Found(g.State)).ToHashSet(StringComparer.Ordinal);
        var list = new List<CollectedPicture>();
        foreach (var game in games)
        {
            var other = GameState.Kind(game.State).Length > 0;
            var won = GameState.Won(game.State);
            var run = other ? null : RogueRun.FromJson(game.State);
            foreach (var shot in Shots(game.Id))
            {
                if (shot.Stage is < 1 or > LadderMath.Stages || gone.Contains(shot.ImagePath)) continue;
                if (other ? won.Contains(shot.Stage) || found.Contains(shot.ImagePath) : run is not null && shot.Round < run.Reached.Count && shot.Stage <= run.Reached[shot.Round])
                    list.Add(new CollectedPicture(game, shot, LadderPrompts.Ranks[LadderPrompts.RankOf(shot.Stage)].Letter));
            }
        }
        return list;
    }

    // What the ordinary sales left to others (AuctionSale.Left).
    private List<AuctionSale.HeldPicture> LeftInSales(IEnumerable<LadderGame> games)
    {
        var list = new List<AuctionSale.HeldPicture>();
        foreach (var game in games)
        {
            if (AuctionSale.FromJson(game.State) is not { IsSpecial: false } sale) continue;
            var shots = Shots(game.Id, 0);
            if (shots.Count == 0) continue;
            var stages = Stages(game.Id, 0);
            list.AddRange(sale.Left(l => shots.FirstOrDefault(s => s.Stage == sale.Stage(l))?.ImagePath ?? "", l => LadderPrompts.LotTitle(stages.FirstOrDefault(s => s.Position == sale.Stage(l))?.Enemies ?? "")));
        }
        return list;
    }

    /// <summary>The pictures of finished conquests never won, and the lots of ordinary sales nobody bought, that someone found: the
    /// lots of the special sales (AuctionSale.Special), without those already sold there or in the sale under way.</summary>
    public List<AuctionSale.Find> Finds()
    {
        var games = Games();
        var taken = games.SelectMany(g => GameState.Found(g.State).Concat(GameState.Gone(g.State))).ToHashSet(StringComparer.Ordinal);
        var states = games.Select(g => g.State).ToList();
        var left = LeftInSales(games);
        taken.UnionWith(AuctionSale.HeldIn(states, left).Select(h => h.Path));
        taken.UnionWith(states.Select(AuctionSale.FromJson).Where(s => s is { IsSpecial: true, IsOver: false }).SelectMany(s => s!.Finds.Skip(s.Results.Count)).Select(f => f.Path));
        var list = left.Where(l => l.Who == AuctionSale.Nobody && !taken.Contains(l.Path)).Select(l => new AuctionSale.Find(l.Path, l.Rank, l.Title)).ToList();
        foreach (var game in games)
        {
            if (ConquestRun.FromJson(game.State) is not { IsOver: true, Complete: false } run) continue;
            var shots = Shots(game.Id, 0);
            var stages = Stages(game.Id, 0);
            for (var b = 1; b <= ConquestRun.Boards; b++)
                if (!run.HasWon(b) && shots.FirstOrDefault(s => s.Stage == ConquestRun.Stage(b)) is { ImagePath.Length: > 0 } shot && !taken.Contains(shot.ImagePath))
                    list.Add(new AuctionSale.Find(shot.ImagePath, ConquestRun.Rank(b), stages.FirstOrDefault(s => s.Position == shot.Stage)?.Name ?? ""));
        }
        return list;
    }

    /// <summary>What the collectors hold (AuctionSale.HeldIn), without the pictures deleted since.</summary>
    public List<AuctionSale.HeldPicture> Held()
    {
        var games = Games();
        var held = AuctionSale.HeldIn(games.Select(g => g.State).ToList(), LeftInSales(games));
        if (held.Count == 0) return held;
        var there = games.Where(g => ConquestRun.Is(g.State) || GameState.Kind(g.State) == AuctionSale.Kind).SelectMany(g => Shots(g.Id, 0)).Select(s => s.ImagePath).ToHashSet(StringComparer.Ordinal);
        return held.Where(h => there.Contains(h.Path)).ToList();
    }

    /// <summary>Buys a picture back from its collector; false when it is no longer there or the coins are missing.</summary>
    public bool PayRansom(string imagePath)
    {
        if (Held().Where(h => h.Path == imagePath).ToList() is not [var one] || Coins() < AuctionRansom.Price(one.Rank)) return false;
        AddOfKind(AuctionRansom.ToJson(imagePath, AuctionRansom.Price(one.Rank)));
        return true;
    }

    /// <summary>Into a collector's house, the tools paid; false when there is nothing to take, no coins, or a break-in under way.</summary>
    public bool StartRaid(int who)
    {
        var loot = Raid.Loot(Held(), who);
        if (loot.Count == 0 || Coins() < Raid.Price(Raid.Level(loot)) || Raid.FromJson(Current(Raid.Kind)?.State) is { Closed: false }) return false;
        StartOfKind("", Raid.New((ulong)Random.Shared.NextInt64(), loot).ToJson());
        return true;
    }

    /// <summary>Writes a break-in's state, unless the stored one is further; false then.</summary>
    public bool SaveRaid(int gameId, Raid raid)
    {
        if (Raid.FromJson(Game(gameId)?.State) is { } there && Raid.IsAhead(there, raid)) return false;
        SaveOfKind(gameId, raid.ToJson());
        return true;
    }

    /// <summary>A game nobody plays (a sale missed, a ransom): kept for what it says, never the current one of its kind.</summary>
    public void AddOfKind(string state)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO LadderGame (Subject, ToolTheme, Currency, State, IsCurrent, CreatedAt, UpdatedAt) VALUES ('', '', '', $st, 0, $now, $now);";
        cmd.Parameters.AddWithValue("$st", state);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.ExecuteNonQuery();
    }

    /// <summary>Writes a sale's state, unless the stored one is as far or further: a choice is never made twice from the same
    /// place; false then.</summary>
    public bool SaveAuction(int gameId, AuctionSale sale)
    {
        if (AuctionSale.FromJson(Game(gameId)?.State) is { } there && !AuctionSale.IsAhead(sale, there)) return false;
        SaveOfKind(gameId, sale.ToJson());
        return true;
    }

    /// <summary>Sells a picture of the collection to the shop: its coins come in, the picture is deleted for good, file
    /// included. Returns the coins, 0 when it is no longer in the collection.</summary>
    public int SellPicture(string imagePath)
    {
        if (Collection().FirstOrDefault(p => p.Shot.ImagePath == imagePath) is not { } mine) return 0;
        var coins = AuctionResale.Price(mine.Rank);
        StartOfKind("", AuctionResale.ToJson(imagePath, coins)); // first: a deletion that fails must not lose the coins
        DeleteShots([mine.Shot]);
        return coins;
    }

    private int Start(string subject, string toolTheme, string currency, string state, string kind)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        using (var off = c.CreateCommand())
        {
            off.Transaction = tx;
            off.CommandText = $"UPDATE LadderGame SET IsCurrent = 0, UpdatedAt = $u WHERE IsCurrent = 1 AND {OfKind};";
            off.Parameters.AddWithValue("$kind", kind);
            off.Parameters.AddWithValue("$u", Now());
            off.ExecuteNonQuery();
        }
        int id;
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO LadderGame (Subject, ToolTheme, Currency, State, IsCurrent, CreatedAt, UpdatedAt)
                VALUES ($s, $t, $c, $st, 1, $now, $now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$s", subject.Trim());
            cmd.Parameters.AddWithValue("$t", toolTheme.Trim());
            cmd.Parameters.AddWithValue("$c", currency.Trim());
            cmd.Parameters.AddWithValue("$st", state);
            cmd.Parameters.AddWithValue("$now", Now());
            id = Convert.ToInt32((long)cmd.ExecuteScalar()!);
        }
        tx.Commit();
        return id;
    }

    public void SaveState(int gameId, LadderState state)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderGame SET State = $st, UpdatedAt = $u WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$st", state.ToJson());
        cmd.Parameters.AddWithValue("$u", Now());
        cmd.Parameters.AddWithValue("$id", gameId);
        cmd.ExecuteNonQuery();
    }

    public void SetCurrency(int gameId, string currency)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderGame SET Currency = $c, UpdatedAt = $u WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$c", currency.Trim());
        cmd.Parameters.AddWithValue("$u", Now());
        cmd.Parameters.AddWithValue("$id", gameId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The game's text changed after the fact: the player said who its pictures show.</summary>
    public void SetSubject(int gameId, string subject)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderGame SET Subject = $s, UpdatedAt = $u WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$s", subject);
        cmd.Parameters.AddWithValue("$u", Now());
        cmd.Parameters.AddWithValue("$id", gameId);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ stages and tools

    public List<LadderStage> Stages(int gameId, int? round = null)
    {
        var list = new List<LadderStage>();
        if (!AppPaths.InSlot) return list;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, GameId, Position, Name, Picture, Round, Enemies, (SELECT Subject FROM LadderGame WHERE Id = $g) FROM LadderStage WHERE GameId = $g"
                          + (round is null ? "" : " AND Round = $r") + " ORDER BY Round, Position, Id;";
        cmd.Parameters.AddWithValue("$g", gameId);
        if (round is { } rr) cmd.Parameters.AddWithValue("$r", rr);
        using var r = cmd.ExecuteReader();
        var seen = new HashSet<(int, int)>();
        while (r.Read())
        {
            var s = new LadderStage { Id = r.GetInt32(0), GameId = r.GetInt32(1), Position = r.GetInt32(2), Name = LadderPrompts.StageName(r.GetString(3), r.IsDBNull(7) ? "" : r.GetString(7)), Picture = r.GetString(4), Round = r.GetInt32(5), Enemies = r.GetString(6) };
            if (seen.Add((s.Round, s.Position))) list.Add(s); // two devices wrote the same stage: the first one counts
        }
        return list;
    }

    /// <summary>A picture's title, written after its sentence (LadderPrompts.TitlesQuestion).</summary>
    public void SetStageName(int gameId, int round, int position, string name)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderStage SET Name = $n WHERE GameId = $g AND Round = $r AND Position = $p;";
        cmd.Parameters.AddWithValue("$n", name.Trim());
        cmd.Parameters.AddWithValue("$g", gameId);
        cmd.Parameters.AddWithValue("$r", round);
        cmd.Parameters.AddWithValue("$p", position);
        cmd.ExecuteNonQuery();
    }

    /// <summary>How many times a picture's title is asked for before the one it has stays.</summary>
    public const int TitleTries = 3;

    /// <summary>The first run, latest game first, with pictures made whose titles are to be written: they say nothing of them (LadderPrompts.NeedsTitle), or
    /// come from before the present way of asking (LadderPrompts.TitleRule). Each one once: see <see cref="Titled"/>.</summary>
    public (LadderGame Game, int Round, List<LadderStage> Stages)? Untitled(DateTime? since = null)
    {
        var done = new HashSet<(int, int, int)>();
        using (var c = _factory.CreateOpenConnection())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT GameId, Round, Position FROM LadderTitled WHERE Rule = $r AND Tries >= $t;";
            cmd.Parameters.AddWithValue("$r", LadderPrompts.TitleRule);
            cmd.Parameters.AddWithValue("$t", TitleTries);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) done.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));
        }
        foreach (var game in Games().OrderByDescending(g => g.CreatedAt))
        {
            var made = Shots(game.Id).Select(s => (s.Round, s.Stage)).ToHashSet();
            var old = game.CreatedAt < (since ?? LadderPrompts.TitleRuleSince);
            if (Stages(game.Id).Where(s => (old || LadderPrompts.NeedsTitle(s.Name, game.Subject)) && made.Contains((s.Round, s.Position)) && !done.Contains((game.Id, s.Round, s.Position)))
                    .GroupBy(s => s.Round).FirstOrDefault() is { } run) return (game, run.Key, run.ToList());
        }
        return null;
    }

    /// <summary>A picture's title was asked for: written, it is never asked again; not (`written` false), a few times at most, restarts included.</summary>
    public void Titled(int gameId, int round, int position, bool written)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO LadderTitled(GameId, Round, Position, Rule, Tries) VALUES ($g, $r, $p, $rule, $n)
            ON CONFLICT(GameId, Round, Position) DO UPDATE SET Tries = CASE WHEN Rule = excluded.Rule THEN Tries + excluded.Tries ELSE excluded.Tries END, Rule = excluded.Rule;
            """;
        cmd.Parameters.AddWithValue("$g", gameId);
        cmd.Parameters.AddWithValue("$r", round);
        cmd.Parameters.AddWithValue("$p", position);
        cmd.Parameters.AddWithValue("$rule", LadderPrompts.TitleRule);
        cmd.Parameters.AddWithValue("$n", written ? TitleTries : 1);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Writes the game's stages (positions 1..n) unless it already has them.</summary>
    public void AddStages(int gameId, IReadOnlyList<(string Name, string Picture)> stages)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        using (var count = c.CreateCommand())
        {
            count.Transaction = tx;
            count.CommandText = "SELECT COUNT(*) FROM LadderStage WHERE GameId = $g;";
            count.Parameters.AddWithValue("$g", gameId);
            if ((long)count.ExecuteScalar()! > 0) return;
        }
        for (var i = 0; i < stages.Count; i++)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO LadderStage (GameId, Position, Name, Picture) VALUES ($g, $p, $n, $d);";
            cmd.Parameters.AddWithValue("$g", gameId);
            cmd.Parameters.AddWithValue("$p", i + 1);
            cmd.Parameters.AddWithValue("$n", stages[i].Name.Trim());
            cmd.Parameters.AddWithValue("$d", stages[i].Picture.Trim());
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<LadderTool> Tools(int gameId)
    {
        var list = new List<LadderTool>();
        if (!AppPaths.InSlot) return list;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, GameId, Tier, Position, Name, Icon, IconPath FROM LadderTool WHERE GameId = $g ORDER BY Tier, Position, Id;";
        cmd.Parameters.AddWithValue("$g", gameId);
        using var r = cmd.ExecuteReader();
        var seen = new HashSet<int>();
        while (r.Read())
        {
            var t = new LadderTool
            {
                Id = r.GetInt32(0), GameId = r.GetInt32(1), Tier = r.GetInt32(2), Position = r.GetInt32(3),
                Name = r.GetString(4), Icon = r.GetString(5), IconPath = r.GetString(6),
            };
            if (t.Position is >= 0 and < LadderMath.TierSize && seen.Add(t.Index)) list.Add(t);
        }
        return list;
    }

    /// <summary>The number of tools that exist without a gap from index 0 (the economy only counts those).</summary>
    public static int ToolCount(IReadOnlyList<LadderTool> tools)
    {
        var n = 0;
        var indexes = tools.Select(t => t.Index).ToHashSet();
        while (indexes.Contains(n)) n++;
        return n;
    }

    /// <summary>Writes a tier of tools unless the game already has it.</summary>
    public void AddTier(int gameId, int tier, IReadOnlyList<(string Name, string Icon)> tools)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        using (var count = c.CreateCommand())
        {
            count.Transaction = tx;
            count.CommandText = "SELECT COUNT(*) FROM LadderTool WHERE GameId = $g AND Tier = $t;";
            count.Parameters.AddWithValue("$g", gameId);
            count.Parameters.AddWithValue("$t", tier);
            if ((long)count.ExecuteScalar()! > 0) return;
        }
        for (var i = 0; i < Math.Min(tools.Count, LadderMath.TierSize); i++)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO LadderTool (GameId, Tier, Position, Name, Icon, IconPath) VALUES ($g, $t, $p, $n, $i, '');";
            cmd.Parameters.AddWithValue("$g", gameId);
            cmd.Parameters.AddWithValue("$t", tier);
            cmd.Parameters.AddWithValue("$p", i);
            cmd.Parameters.AddWithValue("$n", tools[i].Name.Trim());
            cmd.Parameters.AddWithValue("$i", tools[i].Icon.Trim());
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void SetIcon(int toolId, string relativePath)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderTool SET IconPath = $p WHERE Id = $id AND IconPath = '';";
        cmd.Parameters.AddWithValue("$p", relativePath);
        cmd.Parameters.AddWithValue("$id", toolId);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ pictures

    public List<LadderShot> Shots(int gameId, int? round = null)
    {
        var list = new List<LadderShot>();
        if (!AppPaths.InSlot) return list;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, GameId, Round, Stage, ImagePath, CreatedAt, Zones FROM LadderShot WHERE GameId = $g"
                          + (round is null ? "" : " AND Round = $r") + " ORDER BY Round, Stage, Id;";
        cmd.Parameters.AddWithValue("$g", gameId);
        if (round is { } rr) cmd.Parameters.AddWithValue("$r", rr);
        using var r = cmd.ExecuteReader();
        var seen = new HashSet<(int, int)>();
        while (r.Read())
        {
            var s = new LadderShot { Id = r.GetInt32(0), GameId = r.GetInt32(1), Round = r.GetInt32(2), Stage = r.GetInt32(3), ImagePath = r.GetString(4), CreatedAt = Date(r.GetString(5)), Zones = r.GetString(6) };
            if (seen.Add((s.Round, s.Stage))) list.Add(s);
        }
        return list;
    }

    /// <summary>Every picture of every game, newest game first (the gallery).</summary>
    public List<(LadderGame Game, List<LadderShot> Shots)> Gallery() =>
        Games().Select(g => (g, Shots(g.Id))).Where(x => x.Item2.Count > 0).ToList();

    /// <summary>Records a picture of a round (stored first with <see cref="StorePicture"/>); false when another device
    /// already gave that stage its picture (the new file is then removed).</summary>
    public bool AddShot(int gameId, int round, int stage, string relativePath)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using (var exists = c.CreateCommand())
        {
            exists.CommandText = "SELECT COUNT(*) FROM LadderShot WHERE GameId = $g AND Round = $r AND Stage = $s;";
            exists.Parameters.AddWithValue("$g", gameId);
            exists.Parameters.AddWithValue("$r", round);
            exists.Parameters.AddWithValue("$s", stage);
            if ((long)exists.ExecuteScalar()! > 0)
            {
                MediaStorage.DeleteFile(relativePath);
                return false;
            }
        }
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO LadderShot (GameId, Round, Stage, ImagePath, CreatedAt) VALUES ($g, $r, $s, $p, $now);";
        cmd.Parameters.AddWithValue("$g", gameId);
        cmd.Parameters.AddWithValue("$r", round);
        cmd.Parameters.AddWithValue("$s", stage);
        cmd.Parameters.AddWithValue("$p", relativePath);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.ExecuteNonQuery();
        return true;
    }

    // ------------------------------------------------------------------ the roguelike

    /// <summary>A new game whose state is a run (RogueRun JSON) becomes the current one. Returns its id.</summary>
    public int StartRunGame(string subject, string toolTheme, RogueRun run)
    {
        var id = StartGame(subject, toolTheme, "", LadderState.New(run.AsOf));
        SaveRun(id, run);
        return id;
    }

    /// <summary>Writes the run, unless the stored one is further (<see cref="RogueRun.IsAhead"/>: the other device played
    /// on, and the sync brought it here); false then, and the caller takes the stored run.</summary>
    public bool SaveRun(int gameId, RogueRun run)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using (var read = c.CreateCommand())
        {
            read.CommandText = "SELECT State FROM LadderGame WHERE Id = $id;";
            read.Parameters.AddWithValue("$id", gameId);
            if (read.ExecuteScalar() is string stored && RogueRun.FromJson(stored) is { } there && RogueRun.IsAhead(there, run)) return false;
        }
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderGame SET State = $st, UpdatedAt = $u WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$st", run.ToJson());
        cmd.Parameters.AddWithValue("$u", Now());
        cmd.Parameters.AddWithValue("$id", gameId);
        cmd.ExecuteNonQuery();
        return true;
    }

    /// <summary>Writes the 15 stages of run `round` (positions 1..n, with their enemies) unless the run has them.</summary>
    public void AddRunStages(int gameId, int round, IReadOnlyList<(string Name, string Picture, string Enemies)> stages)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var tx = c.BeginTransaction();
        using (var count = c.CreateCommand())
        {
            count.Transaction = tx;
            count.CommandText = "SELECT COUNT(*) FROM LadderStage WHERE GameId = $g AND Round = $r;";
            count.Parameters.AddWithValue("$g", gameId);
            count.Parameters.AddWithValue("$r", round);
            if ((long)count.ExecuteScalar()! > 0) return;
        }
        for (var i = 0; i < stages.Count; i++)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO LadderStage (GameId, Position, Name, Picture, Round, Enemies) VALUES ($g, $p, $n, $d, $r, $e);";
            cmd.Parameters.AddWithValue("$g", gameId);
            cmd.Parameters.AddWithValue("$p", i + 1);
            cmd.Parameters.AddWithValue("$n", stages[i].Name.Trim());
            cmd.Parameters.AddWithValue("$d", stages[i].Picture.Trim());
            cmd.Parameters.AddWithValue("$r", round);
            cmd.Parameters.AddWithValue("$e", stages[i].Enemies);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>The picture's weak points (LadderPrompts.CleanZones), once.</summary>
    /// <summary>The weak points the player placed by hand, replacing the AI's.</summary>
    public void ReplaceZones(int shotId, string zones)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderShot SET Zones = $z WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$z", zones);
        cmd.Parameters.AddWithValue("$id", shotId);
        cmd.ExecuteNonQuery();
    }

    public void SetZones(int shotId, string zones)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE LadderShot SET Zones = $z WHERE Id = $id AND Zones = '';";
        cmd.Parameters.AddWithValue("$z", zones);
        cmd.Parameters.AddWithValue("$id", shotId);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ saved games (settings kept under a name)

    /// <summary>The saved game settings, by name.</summary>
    public List<LadderPreset> Presets()
    {
        var list = new List<LadderPreset>();
        if (!AppPaths.InSlot) return list;
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Subject, ToolTheme, Hint, CreatedAt, UpdatedAt FROM LadderPreset;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new LadderPreset
            {
                Id = r.GetInt32(0), Name = r.GetString(1), Subject = r.GetString(2), ToolTheme = r.GetString(3), Hint = r.GetString(4),
                CreatedAt = Date(r.GetString(5)), UpdatedAt = Date(r.GetString(6)),
            });
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    /// <summary>Keeps settings under a name; a preset of the same name (case ignored) is written over. Returns its id.</summary>
    public int SavePreset(string name, string subject, string toolTheme, string hint)
    {
        Guard();
        name = name.Trim();
        var same = Presets().FirstOrDefault(p => string.Equals(p.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase));
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = same is not null
            ? "UPDATE LadderPreset SET Name = $n, Subject = $s, ToolTheme = $t, Hint = $h, UpdatedAt = $now WHERE Id = $id; SELECT $id;"
            : "INSERT INTO LadderPreset (Name, Subject, ToolTheme, Hint, CreatedAt, UpdatedAt) VALUES ($n, $s, $t, $h, $now, $now); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$s", subject.Trim());
        cmd.Parameters.AddWithValue("$t", toolTheme.Trim());
        cmd.Parameters.AddWithValue("$h", hint.Trim());
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.Parameters.AddWithValue("$id", same?.Id ?? 0);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void DeletePreset(int id)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM LadderPreset WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Deletes pictures (the gallery): their rows and their files, for good.</summary>
    public void DeleteShots(IEnumerable<LadderShot> shots)
    {
        Guard();
        using var c = _factory.CreateOpenConnection();
        // Every row of the same place goes (a second copy hidden behind the shown one would show up in its stead).
        var rows = new Dictionary<long, string>();
        foreach (var s in shots)
        {
            using var find = c.CreateCommand();
            find.CommandText = "SELECT Id, ImagePath FROM LadderShot WHERE GameId = $g AND Round = $r AND Stage = $s;";
            find.Parameters.AddWithValue("$g", s.GameId);
            find.Parameters.AddWithValue("$r", s.Round);
            find.Parameters.AddWithValue("$s", s.Stage);
            using var reader = find.ExecuteReader();
            while (reader.Read()) rows[reader.GetInt64(0)] = reader.IsDBNull(1) ? "" : reader.GetString(1);
            rows.TryAdd(s.Id, s.ImagePath);
        }
        foreach (var (id, path) in rows)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM LadderShot WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
            if (path.Length > 0) MediaStorage.DeleteFile(path);
        }
    }

    /// <summary>Stores a picture (JPEG bytes) as a slot file under <see cref="Folder"/>; returns its relative path.</summary>
    public static string StorePicture(byte[] jpeg)
    {
        Guard();
        var relative = Folder + Guid.NewGuid().ToString("N") + ".jpg";
        MediaStorage.WriteBytes(relative, jpeg);
        return relative;
    }
}
