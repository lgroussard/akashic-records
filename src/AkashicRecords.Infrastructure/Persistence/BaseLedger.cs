using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>What the base (<see cref="HomeBase"/>) does with the Ladder tables: read again and written at once each time, never kept
/// in memory. The phone's BaseLedger.kt is the same.</summary>
public static class BaseLedger
{
    /// <summary>The base and its row (the oldest one when two devices each made theirs), or null before the first count.</summary>
    public static (int Id, HomeBase Base)? Find(LadderRepository repo) => All(repo).Select(b => ((int, HomeBase)?)b).FirstOrDefault();

    private static List<(int Id, HomeBase Base)> All(LadderRepository repo) =>
        repo.Games().Where(g => GameState.Kind(g.State) == HomeBase.Kind).OrderBy(g => g.CreatedAt).ThenBy(g => g.Id)
            .Select(g => (g.Id, Base: HomeBase.FromJson(g.State))).Where(b => b.Base is not null).Select(b => (b.Id, b.Base!)).ToList();

    /// <summary>The pictures the chess hold, with their ranks.</summary>
    public static List<HomeBase.Missing> Hostages(LadderRepository repo) =>
        ChessLedger.Hostages(repo).Select(h => new HomeBase.Missing(h.Shot.ImagePath, LadderPrompts.Ranks[LadderPrompts.RankOf(h.Shot.Stage)].Letter, false)).ToList();

    /// <summary>Every lost picture: stolen from the base, then held by the chess.</summary>
    public static List<HomeBase.Missing> Missing(LadderRepository repo) => (Find(repo)?.Base.Stolen ?? []).Concat(Hostages(repo)).ToList();

    /// <summary>Counts what was played since the last time (<see cref="HomeBase.Settle"/>), the base being made if there is none.
    /// True when something was written.</summary>
    public static bool Settle(LadderRepository repo)
    {
        var now = HomeBase.Tally.Of(repo.Games().Select(g => g.State));
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var all = All(repo);
        if (all.Count == 0)
        {
            var made = HomeBase.New((ulong)Random.Shared.NextInt64(), now);
            made.Settle(now, [], repo.Collection(), []); // the reserve fits what is already there
            repo.StartOfKind("", made.ToJson());
            return true;
        }
        var (id, mine) = all[0];
        var merged = false;
        foreach (var (otherId, other) in all.Skip(1).Where(b => !b.Base.IsEmpty))
        {
            mine.Absorb(other);
            repo.SaveOfKind(otherId, other.ToJson());
            merged = true;
        }
        var freed = new List<string>();
        var changed = mine.Settle(now, Hostages(repo), repo.Collection(), freed, repo.Coins(), time);
        for (var finds = repo.Finds(); ; finds = repo.Finds())
        {
            var step = mine.Step;
            var missed = mine.MissedSale(time, finds.Count);
            changed |= step != mine.Step;
            if (missed is not { } sale) break;
            // It went by without the player: the collectors shared the lots.
            var gone = AuctionSale.Special(sale.Seed, finds, sale.Opened);
            gone.Stop();
            repo.AddOfKind(gone.ToJson());
        }
        if (!changed && !merged) return false;
        repo.SaveOfKind(id, mine.ToJson());
        ChessLedger.FreePaths(repo, freed);
        return true;
    }

    /// <summary>A change asked by the player, given the coins there are now; false when it was refused.</summary>
    public static bool Change(LadderRepository repo, Func<HomeBase, int, bool> change)
    {
        if (Find(repo) is not { } there || !change(there.Base, repo.Coins())) return false;
        repo.SaveOfKind(there.Id, there.Base.ToJson());
        return true;
    }

    /// <summary>To the special sale, when it is open: it becomes the sale under way. False when it is not, or no longer.</summary>
    public static bool StartSpecial(LadderRepository repo, string subject)
    {
        if (Find(repo) is not { } there || repo.Finds() is not { Count: > 0 } finds || there.Base.GoToSale(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is not { } sale) return false;
        repo.StartOfKind(subject, AuctionSale.Special(sale.Seed, finds, sale.Opened).ToJson());
        repo.SaveOfKind(there.Id, there.Base.ToJson());
        return true;
    }

    /// <summary>What the wall gives of one kind (HomeBase.Luck…).</summary>
    public static int Bonus(LadderRepository repo, int kind) => Find(repo)?.Base.Bonus(kind, repo.Collection()) ?? 0;

    /// <summary>The collection as the museum's people see it: who each picture shows and its title (the version's name, and the lot's title at the auction).</summary>
    public static List<Portrait> Portraits(LadderRepository repo, IReadOnlyList<CollectedPicture> collection)
    {
        var list = new List<Portrait>();
        foreach (var game in collection.GroupBy(p => p.Game.Id))
        {
            var from = game.First().Game;
            var who = MuseumPeople.WhoIn(from.Subject);
            var sale = GameState.Kind(from.State) == AuctionSale.Kind;
            var stages = repo.Stages(from.Id).ToDictionary(s => (s.Round, s.Position));
            list.AddRange(game.Select(p => new Portrait(p, who, stages.TryGetValue((p.Shot.Round, p.Shot.Stage), out var s) ? sale ? s.Name + " · " + LadderPrompts.LotTitle(s.Enemies) : s.Name : "")));
        }
        return list;
    }

    /// <summary>The player says who the pictures of a game show; false when the name says nothing.</summary>
    public static bool Name(LadderRepository repo, int gameId, string name)
    {
        if (repo.Game(gameId) is not { } game || MuseumPeople.KeyOf(name).Length == 0) return false;
        repo.SetSubject(gameId, MuseumPeople.WithCharacter(game.Subject, name));
        return true;
    }

    /// <summary>The trapped pictures and those in the safe, still in the collection or not: the chess only look among those there.</summary>
    public static (IReadOnlyCollection<string> Traps, IReadOnlyCollection<string> Safe) ForChess(LadderRepository repo) =>
        Find(repo)?.Base is { } b ? (b.Traps, b.Safe) : ([], []);
}
