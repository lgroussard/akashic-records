using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The pictures by game, for « Base » (LadderView.Base.cs): per game, per run, the stage pictures reached (never the enemies);
// floors not reached are dark locked tiles (no peeking). A picture or a whole run can be deleted for good, after a
// confirmation, except what the run under way still needs (its current floor and the next one: the fight shows them).
// Every copy of a deleted picture goes, and the sync is told at once.
public sealed partial class LadderView
{
    private HashSet<string> _held = new(); // the pictures the chess keep hostage: neither seen nor deleted

    private HashSet<string> _stolen = new(); // the pictures thieves took from the base

    private HashSet<string> _offered = new(); // the lots still to come of the special sale under way

    private sealed record GalleryRun(LadderGame Game, int Round, string Title, List<(int Stage, LadderShot? Shot, bool Open)> Tiles, List<LadderShot> AllShots, List<LadderStage> Stages, bool Conquest = false, string Word = "Tableau", AuctionSale? Auction = null, bool Old = false)
    {
        /// <summary>« Étage 5 », or a conquest's « Tableau 2, rang C ».</summary>
        public string Label(int stage)
        {
            if (Auction is not null) return AuctionLabel(Auction, stage);
            var board = Conquest ? Enumerable.Range(1, ConquestRun.Boards).FirstOrDefault(b => ConquestRun.Stage(b) == stage) : 0;
            return board == 0 ? $"Étage {stage}" : $"{Word} {board}, rang {ConquestRun.Rank(board)}";
        }
    }

    /// <summary>Every game's runs (newest first), with which stage pictures may be seen.</summary>
    private List<GalleryRun> GalleryRuns()
    {
        var list = new List<GalleryRun>();
        var games = _repo.Games();
        var found = games.SelectMany(g => GameState.Found(g.State)).ToHashSet(StringComparer.Ordinal); // a conquest's or a sale's, got later
        _offered = AuctionSale.FromJson(_repo.Current(AuctionSale.Kind)?.State) is { IsOver: false } now ? now.Finds.Skip(now.Results.Count).Select(f => f.Path).ToHashSet(StringComparer.Ordinal) : new();
        foreach (var game in games)
        {
            var shots = _repo.Shots(game.Id);
            var stages = _repo.Stages(game.Id);
            if (ConquestRun.FromJson(game.State) is { } conquest)
            {
                if (shots.Count == 0 && conquest.IsOver) continue;
                var boards = Enumerable.Range(1, ConquestRun.Boards)
                    .Select(b => (Stage: ConquestRun.Stage(b), Shot: shots.FirstOrDefault(s => s.Stage == ConquestRun.Stage(b)), Won: conquest.HasWon(b)))
                    .Select(t => (t.Stage, t.Shot, t.Won || (t.Shot is not null && found.Contains(t.Shot.ImagePath)))).ToList();
                list.Add(new GalleryRun(game, 0, $"Conquête{(conquest.IsOver ? "" : " (en cours)")} · {LadderCriteria.Split(game.Subject).Subject} · {conquest.Wins.Count}/{ConquestRun.Boards} tableaux",
                    boards, shots, stages, Conquest: true));
                continue;
            }
            if (ChessRun.FromJson(game.State) is { } chess)
            {
                if (shots.Count == 0 && !game.IsCurrent) continue;
                var levels = Enumerable.Range(1, ChessRun.Levels)
                    .Select(l => (ChessRun.Stage(l), shots.FirstOrDefault(s => s.Stage == ChessRun.Stage(l)), chess.HasWon(l))).ToList();
                list.Add(new GalleryRun(game, 0, $"Échecs{(game.IsCurrent ? " (en cours)" : "")} · {LadderCriteria.Split(game.Subject).Subject} · {chess.Won.Count}/{ChessRun.Levels} niveaux",
                    levels, shots, stages, Conquest: true, Word: "Niveau"));
                continue;
            }
            if (AuctionSale.FromJson(game.State) is { } sale)
            {
                if (AuctionGallery(game, sale, shots, stages, found) is { } lots) list.Add(lots);
                continue;
            }
            var run = RogueRun.FromJson(game.State);
            if (run is not null)
            {
                var last = Math.Max(run.RunIndex, Math.Max(shots.Count == 0 ? 0 : shots.Max(s => s.Round), stages.Count == 0 ? 0 : stages.Max(s => s.Round)));
                for (var r = last; r >= 0; r--)
                {
                    var roundShots = shots.Where(s => s.Round == r).ToList();
                    var roundStages = stages.Where(s => s.Round == r).ToList();
                    var inProgress = game.IsCurrent && r == run.RunIndex && !run.Over;
                    // A run whose pictures were deleted is gone (its floor names stay in the base, as on the phone).
                    if (roundShots.Count == 0 && !inProgress) continue;
                    var reached = r < run.Reached.Count ? run.Reached[r] : 0;
                    var tiles = Enumerable.Range(1, RogueMath.Floors)
                        .Select(f => (f, roundShots.FirstOrDefault(s => s.Stage == f), f <= reached)).ToList();
                    var current = inProgress ? " (en cours)" : "";
                    list.Add(new GalleryRun(game, r, $"Run {r + 1}{current} · {LadderCriteria.Split(game.Subject).Subject} · {reached}/{RogueMath.Floors} étages", tiles, roundShots, roundStages));
                }
                continue;
            }
            // An older idle game: every picture of its earlier rounds, the current round up to the stage it reached.
            var state = LadderState.FromJson(game.State, DateTime.UtcNow);
            foreach (var round in shots.GroupBy(s => s.Round).OrderByDescending(g => g.Key))
            {
                var limit = round.Key < state.Round ? LadderMath.Stages : LadderMath.StageReached(state);
                var tiles = Enumerable.Range(1, LadderMath.Stages)
                    .Select(f => (f, round.FirstOrDefault(s => s.Stage == f), f <= limit)).ToList();
                list.Add(new GalleryRun(game, round.Key, $"Manche {round.Key + 1} · {game.Subject} (ancien jeu)", tiles, round.ToList(),
                    stages.Where(s => s.Round == round.Key).ToList(), Old: true));
            }
        }
        return list;
    }

    /// <summary>A picture that cannot be seen: dark, with what it is, why, and a line under it. As wide as a tile of the base.</summary>
    private static FrameworkElement LockedTile(string label, string why, string under = " ")
    {
        var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        foreach (var line in new[] { Fixed(label, 14, OnBackdrop, FontWeights.SemiBold), Fixed(why, 12, OnBackdrop) })
        {
            line.TextAlignment = TextAlignment.Center;
            inner.Children.Add(line);
        }
        var tile = new StackPanel { Width = 150, Margin = new Thickness(4, 4, 12, 12) };
        tile.Children.Add(new Border { Width = 150, Height = 150, CornerRadius = new CornerRadius(8), Background = Rgb(0x3A332E), Child = inner });
        var caption = Text(under, 12.5);
        caption.Margin = new Thickness(0, 4, 0, 0);
        tile.Children.Add(caption);
        return tile;
    }

    /// <summary>Why a picture must stay (the run under way fights on its floor, or shows the floor below's picture as
    /// the one it opened last: the boss), or null when it may go.</summary>
    private string? Kept(LadderGame game, LadderShot shot)
    {
        if (_held.Contains(shot.ImagePath)) return "Cette image est en otage aux échecs : récupère-la d'abord.";
        if (_stolen.Contains(shot.ImagePath)) return "Cette image a été volée : retrouve-la d'abord.";
        if (_offered.Contains(shot.ImagePath)) return "Cette image passe dans la vente en cours : elle pourra être supprimée plus tard.";
        if (ChessRun.FromJson(game.State) is { } chess)
            return game.IsCurrent && Enumerable.Range(1, ChessRun.Levels).Any(l => ChessRun.Stage(l) == shot.Stage && !chess.HasWon(l))
                ? "La série en cours a encore besoin de cette image : elle pourra être supprimée une fois gagnée." : null;
        if (ConquestRun.FromJson(game.State) is { } conquest)
            return !conquest.IsOver && shot.Stage >= ConquestRun.Stage(conquest.Board)
                ? "La conquête en cours a encore besoin de cette image : elle pourra être supprimée plus tard." : null;
        if (AuctionSale.FromJson(game.State) is { } sale)
            return !sale.IsOver && !sale.IsPlayed(shot.Stage) ? "La vente en cours a encore besoin de cette image : elle pourra être supprimée plus tard." : null;
        if (!game.IsCurrent || RogueRun.FromJson(game.State) is not { } run || run.Over || shot.Round != run.RunIndex) return null;
        var floor = LadderPrompts.IsEnemyStage(shot.Stage) ? (shot.Stage - 100) / 2 : shot.Stage;
        return floor >= KeptFrom(run)
            ? "La run en cours a encore besoin de cette image : elle pourra être supprimée quand la run sera montée plus haut ou finie."
            : null;
    }

    /// <summary>The first floor whose pictures the run under way still needs.</summary>
    private static int KeptFrom(RogueRun run) => Math.Max(1, run.Floor - 1);

    private void AskDeleteShot(GalleryRun run, LadderShot shot)
    {
        if (Kept(run.Game, shot) is { } why) { Confirm("Cette image doit rester", why, "OK"); return; }
        var trapped = BaseLedger.Find(_repo)?.Base.Traps.Contains(shot.ImagePath) == true;
        if (!Confirm("Supprimer cette image ?", $"L'image ({run.Label(shot.Stage)}) est effacée pour de bon.{(trapped ? " Son piège est perdu avec elle." : "")} Ce ne pourra pas être annulé.", "Supprimer")) return;
        BsLeave(shot.ImagePath);
        Delete(new[] { shot });
    }

    private void AskDeleteRun(GalleryRun run)
    {
        var deletable = run.AllShots.Where(s => Kept(run.Game, s) is null).ToList();
        var kept = run.AllShots.Count - deletable.Count;
        if (deletable.Count == 0)
        {
            Confirm("Ces images doivent rester", "La partie en cours en a encore besoin.", "OK");
            return;
        }
        var stagePictures = deletable.Count(s => !LadderPrompts.IsEnemyStage(s.Stage));
        var text = $"{stagePictures} image{(stagePictures > 1 ? "s" : "")}{(deletable.Count > stagePictures ? " et les images de ses ennemis" : "")} " +
                   "sont effacées pour de bon. Ce ne pourra pas être annulé.";
        if (BaseLedger.Find(_repo)?.Base.Traps is { Count: > 0 } traps && deletable.Any(s => traps.Contains(s.ImagePath))) text += " Les pièges posés dessus sont perdus avec elles.";
        if (kept > 0)
            text += "\n\nLa partie est en cours : les images dont elle a encore besoin restent.";
        if (!Confirm(kept > 0 ? "Supprimer les images déjà passées ?" : run.Conquest || run.Auction is not null ? "Supprimer cette partie ?" : "Supprimer cette run ?", text, "Supprimer")) return;
        Delete(deletable);
    }

    private void Delete(IReadOnlyCollection<LadderShot> shots)
    {
        try { _repo.DeleteShots(shots); }
        catch (Exception ex) { Confirm("Suppression impossible", ex.Message, "OK"); return; }
        AkashicRecords.App.Sync.SyncService.Instance.RunSoon(); // sent before the other device touches these rows again
        Forget(shots.Select(s => s.ImagePath).ToList());
        if (_base) ShowTab();
    }

    // Pictures no longer there: out of memory too.
    private void Forget(IReadOnlyCollection<string> paths)
    {
        foreach (var key in _pictures.Keys.Where(k => paths.Any(p => k.StartsWith(p + "|", StringComparison.OrdinalIgnoreCase))).ToList())
            _pictures.Remove(key);
        ReloadRows();
    }
}
