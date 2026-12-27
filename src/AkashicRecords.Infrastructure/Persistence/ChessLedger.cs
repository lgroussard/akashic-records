using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>What the chess series (<see cref="ChessRun"/>) do with the Ladder tables: saved, their hostages counted and freed
/// across every series. The phone's ChessLedger.kt is the same.</summary>
public static class ChessLedger
{
    /// <summary>Writes a series, unless the stored one is further (played on the other device); false then.</summary>
    public static bool Save(LadderRepository repo, int gameId, ChessRun run)
    {
        if (ChessRun.FromJson(repo.Game(gameId)?.State) is { } there && ChessRun.IsAhead(there, run)) return false;
        repo.SaveOfKind(gameId, run.ToJson());
        return true;
    }

    /// <summary>The hostages of every series: which level holds them, and the picture's row when it is still there.</summary>
    public static List<(int Level, LadderShot Shot)> Hostages(LadderRepository repo)
    {
        var games = repo.Games();
        var held = games.Select(g => ChessRun.FromJson(g.State)).OfType<ChessRun>().SelectMany(r => r.Hostages).ToList();
        if (held.Count == 0) return [];
        var shots = games.SelectMany(g => repo.Shots(g.Id)).GroupBy(s => s.ImagePath, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return held.Where(h => shots.ContainsKey(h.Path)).Select(h => (h.Level, shots[h.Path])).OrderBy(h => h.Level).ToList();
    }

    /// <summary>After a win at this level: the hostages of the other series, held up to it, go back. Returns how many.</summary>
    public static int FreeElsewhere(LadderRepository repo, int gameId, int level)
    {
        var freed = 0;
        foreach (var game in repo.Games())
        {
            if (game.Id == gameId || ChessRun.FromJson(game.State) is not { } run) continue;
            var n = run.Free(level);
            if (n == 0) continue;
            repo.SaveOfKind(game.Id, run.ToJson());
            freed += n;
        }
        return freed;
    }

    /// <summary>These pictures go back to the collection, whichever series held them.</summary>
    public static void FreePaths(LadderRepository repo, IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        foreach (var game in repo.Games())
            if (ChessRun.FromJson(game.State) is { } run && run.Free(paths) > 0) repo.SaveOfKind(game.Id, run.ToJson());
    }

    /// <summary>A hostage back against coins; false when it is no longer held or the coins are missing.</summary>
    public static bool Ransom(LadderRepository repo, string path, string rank)
    {
        var price = ChessRun.RansomPrice(rank);
        if (repo.Coins() < price) return false;
        foreach (var game in repo.Games())
        {
            if (ChessRun.FromJson(game.State) is not { } run || !run.Ransom(path, price)) continue;
            repo.SaveOfKind(game.Id, run.ToJson());
            return true;
        }
        return false;
    }

    /// <summary>Every series learns which of its pictures are there (ChessRun.Waiting): deleted later, they are not made again.</summary>
    public static void NotePictures(LadderRepository repo)
    {
        foreach (var game in repo.Games())
            if (ChessRun.FromJson(game.State) is { Waiting.Count: > 0 } run && run.NotePictures(repo.Shots(game.Id, 0).Select(s => s.Stage).ToHashSet())) repo.SaveOfKind(game.Id, run.ToJson());
    }

    /// <summary>The next picture to make, whatever the series: the one being played first, then those won and still without theirs.</summary>
    public static (LadderGame Game, ChessRun Run, int Level)? NextPicture(LadderRepository repo)
    {
        foreach (var game in repo.Games().Where(g => ChessRun.Is(g.State)).OrderByDescending(g => g.IsCurrent))
            if (ChessRun.FromJson(game.State) is { } run && run.NextPicture(repo.Shots(game.Id, 0).Select(s => s.Stage).ToHashSet(), game.IsCurrent) is > 0 and var level)
                return (game, run, level);
        return null;
    }
}
