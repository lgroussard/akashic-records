using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App;

public partial class App
{
    /// <summary>`--screenshot Chess <png>`: the chess's screens (setup, levels, a game under way, won, lost, base) in a throw-away
    /// profile slot, with the picture named by CONQUEST_PICTURE everywhere: nothing is left to make, no AI is called.</summary>
    private async void CaptureChess(string outputPath)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var key = ProfileSlotKey.Derive("check " + Guid.NewGuid().ToString("N"));
        Window? window = null;
        var exit = 1;
        try
        {
            ProfileSlotSession.Enter(key);
            new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
            var view = new Views.LadderView(new ConfigService().Load());
            var desk = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x5C)) };
            desk.Children.Add(view);
            window = new Window
            {
                Width = 1200, Height = 860, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Content = desk, Title = "check",
            };
            Sync.LadderWorker.Instance.Off = true; // one screen lacks its picture: nothing is made for it
            window.Show();
            async Task Capture(string name)
            {
                await Task.Delay(700);
                CaptureElement(desk, Path.ChangeExtension(outputPath, null) + "-" + name + ".png");
            }
            view.ShowChessForCheck();
            await Capture("depart");

            var repo = new LadderRepository(new SqliteConnectionFactory());
            var picture = File.ReadAllBytes(Environment.GetEnvironmentVariable("CONQUEST_PICTURE") ?? throw new InvalidOperationException("CONQUEST_PICTURE manque."));
            int Fill(int id)
            {
                repo.AddRunStages(id, 0, Enumerable.Range(1, LadderMath.Stages).Select(i => ("Au chaudron", "x", "")).ToList());
                for (var l = 1; l <= ChessRun.Levels; l++) repo.AddShot(id, 0, ChessRun.Stage(l), LadderRepository.StorePicture(picture));
                return id;
            }
            // Pictures to take hostage, won in a conquest.
            var conquest = ConquestRun.New(11);
            for (var b = 1; b <= ConquestRun.Boards; b++) { conquest.WinBoard(80, 20); conquest.GoOn(); }
            Fill(repo.StartConquest("Une sorcière, de plus en plus puissante", conquest));

            var run = ChessRun.New(21);
            var id = Fill(repo.StartOfKind("Une sorcière, de plus en plus puissante", run.ToJson()));
            void PlayOut(int level, int mine, int moves = 1000)
            {
                if (run.Phase == ChessRun.Over) run.Leave();
                run.Start(level);
                while (run.Playing && (run.Moves.Count < moves || !run.PlayerToMove))
                {
                    if (run.PlayerToMove) run.PlayerMove(new ChessEngine(run.Board).Best(mine, run.MoveSeed));
                    else run.ComputerMove(new ChessEngine(run.Board).Best(level, run.MoveSeed), repo.Collection());
                }
                ChessLedger.Save(repo, id, run);
            }
            await Task.Run(() => PlayOut(3, 1));
            view.ShowChessForCheck();
            await Capture("perdu");
            await Task.Run(() => PlayOut(1, 3));
            run.Leave();
            ChessLedger.Save(repo, id, run);
            view.ShowChessForCheck();
            await Capture("niveaux");
            await Task.Run(() => PlayOut(4, 3, 24));
            var picked = run.Playing ? run.Board.LegalMoves().GroupBy(ChessBoard.From).OrderByDescending(g => g.Count()).First().Key : -1;
            view.ShowChessForCheck(picked);
            await Capture("partie");
            if (run.Playing) run.GiveUp();
            await Task.Run(() => PlayOut(3, 5));
            view.ShowChessForCheck();
            await Capture("gagne");
            // The base, then a trap that works: the house, a few turns in, and out.
            // An old idle game, two stages reached, one picture not reached yet.
            var idle = repo.StartGame("Un phare", "", "", new LadderState { AsOf = DateTime.UtcNow, Round = 1 });
            for (var i = 1; i <= 3; i++) repo.AddShot(idle, 0, i, LadderRepository.StorePicture(picture));
            repo.StartConquest("Un phare", ConquestRun.New(12));
            view.ShowBaseForCheck();
            var mine = repo.Collection();
            BaseLedger.Change(repo, (b, _) =>
            {
                foreach (var p in mine.Take(3)) b.Put(p.Shot.ImagePath, HomeBase.Hall, mine);
                b.Put(mine[3].Shot.ImagePath, HomeBase.InSafe, mine);
                b.BuyRoom(9999);
                b.BuyRoom(9999);
                b.Hire(HomeBase.Guide, 9999);
                b.Settle(new HomeBase.Tally(b.Finished + 1, b.Victories, [], b.Climb + 120, b.Summits + 1), [], mine, [], 9999);
                b.Fill(1, mine);
                return b.BuyTrap(mine.First(p => p.Rank == "C").Shot.ImagePath, "C", 9999);
            });
            view.ShowBaseForCheck();
            await Capture("base");
            view.ScrollBaseForCheck(700);
            await Capture("salles");
            view.ShowBaseForCheck(page: 1);
            await Capture("maison-base");
            // Someone out of their frames: three games whose titles go with three rooms.
            var titles = new[] { "Sur la plage", "La forêt la nuit", "Au bal", "Au bal du soir", "La mer calme" };
            foreach (var title in titles)
            {
                var won = ConquestRun.New(11);
                for (var b = 1; b <= ConquestRun.Boards; b++) { won.WinBoard(80, 20); won.GoOn(); }
                var game = repo.StartConquest(LadderCriteria.Join("Une aventurière en voyage", [], LadderCriteria.PersonOf([], "", "Tracer d'Overwatch")), won);
                repo.AddRunStages(game, 0, Enumerable.Range(1, LadderMath.Stages).Select(i => (title, "x", "")).ToList());
                for (var b = 1; b <= ConquestRun.Boards; b++) repo.AddShot(game, 0, ConquestRun.Stage(b), LadderRepository.StorePicture(picture));
            }
            BaseLedger.Change(repo, (b, _) => { b.BuyRoom(99999); return b.SetTheme(1, "plage mer", 0) && b.SetTheme(2, "forêt", 0) && b.SetTheme(3, "bal", 0); });
            view.ShowBaseForCheck(page: 2);
            await Capture("incarner");
            BaseLedger.Change(repo, (b, _) => b.Embody("tracer", "Tracer", "Toujours joyeuse, elle plaisante pour cacher sa peur.", b.ShownIn(BaseLedger.Portraits(repo, repo.Collection())), 99999));
            view.ShowBaseForCheck(page: 2);
            await Capture("personnages");
            view.ShowRoomForCheck(BaseLedger.Find(repo)!.Value.Base.WhereIs(0));
            view.ScrollBaseForCheck(500);
            await Capture("rencontre-salle");
            view.ShowMeetingForCheck("tracer", BaseLedger.Find(repo)!.Value.Base.WhereIs(0));
            await Capture("rencontre");
            mine = repo.Collection();
            view.ShowBaseForCheck(mine.First(p => p.Rank == "B").Shot.ImagePath);
            await Capture("base-image");
            run = ChessRun.New(22);
            id = Fill(repo.StartOfKind("Une sorcière, de plus en plus puissante", run.ToJson()));
            run.Start(2, 3);
            foreach (var m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".Split(' '))
                if (run.PlayerToMove) run.PlayerMove(run.Board.Parse(m)); else run.ComputerMove(run.Board.Parse(m), mine, [mine.First(p => p.Rank == "C").Shot.ImagePath]);
            run.GiveUp();
            ChessLedger.Save(repo, id, run);
            view.ShowChessForCheck();
            await Capture("piege");
            run.Enter(ChessLedger.Hostages(repo).Select(h => h.Shot.ImagePath).ToList());
            for (var i = 0; i < 3; i++)
                for (var m = 1; m <= 5; m++)
                    if (run.House!.To(run.House.At, m % 5) is >= 0 and var to && !run.House.Danger()[to]) { run.RobMove(m % 5); break; }
            ChessLedger.Save(repo, id, run);
            view.ShowChessForCheck();
            await Capture("maison");
            // A series whose picture is not made yet: the game goes on without it.
            var bare = ChessRun.New(8);
            bare.Start(2);
            foreach (var m in new[] { "e2e4", "d7d5", "e4d5" })
                if (bare.PlayerToMove) bare.PlayerMove(bare.Board.Parse(m)); else bare.ComputerMove(bare.Board.Parse(m), []);
            await Task.Run(() => PlayOut(5, 1, 12));
            view.ShowBaseForCheck(byGame: true, page: 3);
            view.ScrollBaseForCheck(300);
            await Capture("parties");
            view.ShowBaseForCheck(page: 1);
            view.ScrollBaseForCheck(700);
            await Capture("perdues");
            view.ShowBaseForCheck(page: 3);
            view.ScrollBaseForCheck(9999);
            await Capture("ancien");
            repo.StartOfKind("Un phare", bare.ToJson());
            view.ShowChessForCheck();
            await Capture("sans-image");
            exit = 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); }
        finally
        {
            window?.Close();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            SlotSpace.WipeLocal(key.SlotId);
            Shutdown(exit);
        }
    }
}
