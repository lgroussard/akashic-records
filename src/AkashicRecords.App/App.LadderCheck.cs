using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App;

// Headless check of the game (« Jeux », the roguelike), end to end: `--ladder-check <outDir> [speed]` makes a throw-away
// profile slot in this exe's folder (random passphrase, never shown), starts a run with a neutral test subject, waits
// for floor 1 to be ready (the real AI work), then plays by script (4 clicks a second with half the pink zones caught,
// every skill when ready, buys what it can, the first offer each time, farms while the gauge is green) through floor 1's
// boss and farm, capturing every screen into outDir, writes what happened (check.txt), then deletes the throw-away slot.
// `speed` = quarter-second steps played per frame × 4 (20 → 5 steps, about 30× real time). Runs beside the normal app.
public partial class App
{
    private const string CheckSubject = "Une petite graine qui pousse jusqu'à devenir un arbre géant et ancien";
    private const string CheckTheme = "Jardinage : du petit arrosoir au grand jardinier";

    /// <summary>`--screenshot LadderSetup <png>`: the setup screen filled with a neutral sample, in a throw-away profile
    /// slot of this exe's folder (« -bas »: its last fields); no run is started and no AI is called.</summary>
    private async void CaptureLadderSetup(string outputPath)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var key = ProfileSlotKey.Derive("check " + Guid.NewGuid().ToString("N"));
        Window? window = null;
        var exit = 1;
        try
        {
            ProfileSlotSession.Enter(key);
            new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
            var text = LadderCriteria.Join("De plus en plus puissante, sous les lanternes", [("une veste simple", "une armure dorée"), ("vêtements secs", "vêtements trempés par la pluie")],
                LadderCriteria.PersonOf(["", "35 ans"], "gants noirs", "Tracer d'Overwatch"));
            text = LadderCriteria.WithPlace(text, "un vieux phare, murs de pierre ronds, escalier en colimaçon");
            text = LadderCriteria.WithFixed(text, "les gants noirs, la mèche blanche");
            new LadderRepository(new SqliteConnectionFactory()).SavePreset("Tracer", text, "Magie : de la bougie au dragon", "");
            var view = new Views.LadderView(new ConfigService().Load());
            var desk = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x5C)) };
            desk.Children.Add(view);
            window = new Window
            {
                Width = 1200, Height = 1500, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Content = desk, Title = "check",
            };
            window.Show();
            await Task.Delay(1200);
            CaptureElement(desk, Path.ChangeExtension(outputPath, null) + "-vide.png");
            view.FillForCheck(text, "Magie : de la bougie au dragon");
            await Task.Delay(400);
            CaptureElement(desk, outputPath);
            // The fields further down than the window goes.
            if (view.SetupFields is { } fields)
            {
                DependencyObject? up = fields.Theme;
                while (up is not null and not ScrollViewer { ComputedVerticalScrollBarVisibility: Visibility.Visible }) up = VisualTreeHelper.GetParent(up);
                (up as ScrollViewer)?.ScrollToEnd();
                await Task.Delay(300);
                CaptureElement(desk, Path.ChangeExtension(outputPath, null) + "-bas.png");
            }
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

    /// <summary>`--screenshot Conquest <png>`: the conquest's screens (setup, a board half played, won, over, gallery) in a
    /// throw-away profile slot, with the picture named by CONQUEST_PICTURE on every board: nothing is left to make, no AI is called.</summary>
    private async void CaptureConquest(string outputPath)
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
            window.Show();
            async Task Capture(string name)
            {
                await Task.Delay(700);
                CaptureElement(desk, Path.ChangeExtension(outputPath, null) + "-" + name + ".png");
            }
            view.ShowConquestForCheck();
            await Capture("depart");

            var repo = new LadderRepository(new SqliteConnectionFactory());
            var run = ConquestRun.New(11);
            var id = repo.StartConquest("Une sorcière, de plus en plus puissante", run);
            repo.AddRunStages(id, 0, Enumerable.Range(1, LadderMath.Stages).Select(i => ("Au chaudron", "x", "")).ToList());
            var picture = File.ReadAllBytes(Environment.GetEnvironmentVariable("CONQUEST_PICTURE") ?? throw new InvalidOperationException("CONQUEST_PICTURE manque."));
            for (var b = 1; b <= ConquestRun.Boards; b++) repo.AddShot(id, 0, ConquestRun.Stage(b), LadderRepository.StorePicture(picture));
            run.WinBoard(78, 31);
            run.GoOn();
            run.WinBoard(76, 18);
            run.GoOn();
            run.LoseLife();
            repo.SaveConquest(id, run);

            // Board 3 played by random strokes until about half is won and a line is being drawn.
            var board = new ConquestBoard(3, 5);
            var rng = new Random(4);
            for (var stroke = 0; stroke < 4000 && !(board.Percent >= 45 && board.Trail.Count > 14); stroke++)
            {
                var direction = rng.Next(1, 5);
                for (var i = rng.Next(10, 60); i > 0 && board.Percent < 70; i--) board.Tick(direction);
            }
            view.ShowConquestForCheck(board);
            await Capture("tableau");
            run.WinBoard(81, 22);
            repo.SaveConquest(id, run);
            view.ShowConquestForCheck();
            await Capture("gagne");
            run.GoOn();
            for (var i = 0; i < 3; i++) run.LoseLife();
            repo.SaveConquest(id, run);
            view.ShowConquestForCheck();
            await Capture("fin");
            view.ShowPicturesForCheck();
            await Capture("base");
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

    /// <summary>`--screenshot Auction <png>`: the auction's screens in a throw-away profile slot, with the picture named by
    /// CONQUEST_PICTURE on every lot: nothing is left to make, no AI is called.</summary>
    private async void CaptureAuction(string outputPath)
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
            window.Show();
            async Task Capture(string name)
            {
                await Task.Delay(700);
                CaptureElement(desk, Path.ChangeExtension(outputPath, null) + "-" + name + ".png");
            }
            view.ShowAuctionForCheck();
            await Capture("depart");

            var repo = new LadderRepository(new SqliteConnectionFactory());
            repo.StartOfKind("", "{\"kind\":\"check\",\"coins\":640}"); // coins earned elsewhere
            var sale = AuctionSale.New(23);
            var id = repo.StartOfKind("Une sorcière, de plus en plus puissante", sale.ToJson());
            repo.AddRunStages(id, 0, Enumerable.Range(1, LadderMath.Stages).Select(i => ("Au chaudron", "x", "Le chat juge la poussière")).ToList());
            var picture = File.ReadAllBytes(Environment.GetEnvironmentVariable("CONQUEST_PICTURE") ?? throw new InvalidOperationException("CONQUEST_PICTURE manque."));
            foreach (var stage in sale.Stages()) repo.AddShot(id, 0, stage, LadderRepository.StorePicture(picture));
            view.ShowAuctionForCheck();
            await Capture("lot");
            // Every lot by the same clicks as a player; one capture of each kind of screen.
            var taken = new HashSet<string>();
            async Task Once(string name) { if (taken.Add(name)) await Capture(name); }
            AuctionSale Now() => AuctionSale.FromJson(repo.Current(AuctionSale.Kind)!.State)!;
            for (var guard = 0; guard < 200 && !Now().IsOver; guard++)
            {
                var now = Now();
                if (now.Phase == AuctionSale.Show) view.PlayAuctionForCheck((s, _) => s.Open());
                else if (now.Phase == AuctionSale.Bidding)
                {
                    if (guard > 1) await Once("mise");
                    if (now.NextPrice <= (now.RankIndex(now.Lot) >= 3 ? 320 : 70) && now.CanRaise(repo.Coins(), false)) view.PlayAuctionForCheck((s, c) => s.RaiseBid(c, false));
                    else view.PlayAuctionForCheck((s, _) => s.Leave());
                }
                else
                {
                    await Once(now.Results[^1].Buyer == AuctionSale.Me ? "gagne" : "perdu");
                    view.PlayAuctionForCheck((s, _) => s.GoOn());
                }
            }
            await Capture("fin");
            view.ShowHeldForCheck();
            await Capture("perdues");
            // A conquest lost at its second board: three of the pictures not won come back in a special sale.
            var lost = ConquestRun.New(23);
            lost.WinBoard(80, 20);
            lost.GoOn();
            lost.Stop();
            var conquest = repo.StartConquest("Une sorcière, de plus en plus puissante", lost);
            repo.AddRunStages(conquest, 0, Enumerable.Range(1, LadderMath.Stages).Select(i => ("Gardienne du phare " + i, "x", "")).ToList());
            foreach (var game in new[] { conquest, repo.StartConquest("Une fée", lost) }) for (var b = 1; b <= ConquestRun.Boards; b++) repo.AddShot(game, 0, ConquestRun.Stage(b), LadderRepository.StorePicture(picture));
            view.ShowAuctionForCheck();
            await Capture("invitation");
            view.ShowPlanForCheck(true);
            await Capture("planning");
            view.ShowPlanForCheck(false);
            view.StartSpecial();
            await Capture("speciale");
            while (!Now().IsOver)
            {
                var now = Now();
                if (now.Phase == AuctionSale.Show) view.PlayAuctionForCheck((s, _) => s.Open());
                else if (now.Phase == AuctionSale.Bidding)
                {
                    if (now.Lot == 1 && now.CanRaise(repo.Coins(), false)) view.PlayAuctionForCheck((s, c) => s.RaiseBid(c, false));
                    else view.PlayAuctionForCheck((s, _) => s.Leave());
                }
                else
                {
                    await Once(now.Results[^1].Buyer == AuctionSale.Me ? "speciale-gagne" : "speciale-perdu");
                    view.PlayAuctionForCheck((s, _) => s.GoOn());
                }
            }
            await Capture("speciale-fin"); // the next one's hour above it
            repo.AddOfKind(GameState.Start + "gift\",\"coins\":300,\"won\":[]}");
            view.ShowPlanForCheck(true);
            await Capture("planning-suite");
            view.ShowPlanForCheck(false);
            view.ShowHeldForCheck();
            await Capture("collectionneurs");
            repo.StartRaid(repo.Held()[0].Who);
            view.ShowAuctionForCheck();
            await Capture("cambriolage");
            var robbed = Raid.FromJson(repo.Current(Raid.Kind)!.State)!;
            robbed.House.Leave();
            repo.SaveRaid(repo.Current(Raid.Kind)!.Id, robbed);
            view.ShowAuctionForCheck();
            await Capture("cambriolage-fin");
            robbed.Close();
            repo.SaveRaid(repo.Current(Raid.Kind)!.Id, robbed);
            view.ShowAuctionForCheck(shop: true);
            await Capture("boutique");
            var mine = repo.Collection()[0];
            view.ShowAuctionForCheck(shop: true, selling: mine.Shot);
            await Capture("vendre");
            repo.SellPicture(mine.Shot.ImagePath);
            view.ShowPicturesForCheck();
            await Capture("base");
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

    private async void RunLadderCheck(string outDir, double speed)
    {
        var report = new StringBuilder();
        var exit = 1;
        var key = ProfileSlotKey.Derive("check " + Guid.NewGuid().ToString("N"));
        Window? window = null;
        Views.LadderView? view = null;
        var comfy = Sync.ComfyUi.Instance.Dir;
        var before = ComfyFiles(comfy);
        try
        {
            Directory.CreateDirectory(outDir);
            ProfileSlotSession.Enter(key);
            new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
            Views.LadderView.Speed = speed;
            Sync.ComfyUi.ShareRunningForCheck = true;
            var steps = Math.Max(1, (int)Math.Round(speed / 4));
            report.AppendLine($"speed {speed}: {steps} quarter-second steps per frame");
            // A test style, named in the subject and the theme: its file (an empty add-on, valid but changing nothing)
            // must be placed in ComfyUI's loras folder while the pictures and the icons are made.
            var styleName = "Essaistyle";
            var empty = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".safetensors");
            File.WriteAllBytes(empty, [2, 0, 0, 0, 0, 0, 0, 0, (byte)'{', (byte)'}']);
            var stored = new MediaStorage().ImportStyleFile(empty);
            File.Delete(empty);
            new StyleRepository(new SqliteConnectionFactory()).Add(new ImageStyle
            {
                Name = styleName, Trigger = "essai_trigger", Words = "test words", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
                Layers = { new StyleLayer(stored, 1.0, "empty.safetensors") },
            });
            var styleSeen = 0;
            var loras = comfy is null ? null : Path.Combine(comfy, @"ComfyUI\models\loras");

            view = new Views.LadderView(new ConfigService().Load());
            var desk = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x5C)) };
            desk.Children.Add(view);
            window = new Window
            {
                Width = 1600, Height = 1000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Content = desk, Title = "check",
            };
            window.Show();
            await Task.Delay(1500);
            if (view.SetupFields is { } fields)
            {
                fields.Subject.Text = CheckSubject;
                fields.Theme.Text = CheckTheme;
            }
            await Task.Delay(500);
            var captured = new List<string>();
            void Capture(string name)
            {
                if (captured.Contains(name)) return;
                CaptureElement(desk, Path.Combine(outDir, name));
                captured.Add(name);
            }
            Capture("rogue-setup.png");

            var watch = Stopwatch.StartNew();
            view.Scripted = true;
            view.StartRun(CheckSubject + ", " + styleName, CheckTheme + ", " + styleName, "");
            var repo = new LadderRepository(new SqliteConnectionFactory());
            var marks = new List<(string What, TimeSpan At)>();
            void Mark(string what) { if (marks.All(m => m.What != what)) marks.Add((what, watch.Elapsed)); }
            var errors = new List<string>();
            var rng = new Random(7);
            var gameTime = 0.0;
            var lastLog = TimeSpan.Zero;
            var farmLeft = false;
            var farmKillsAtLeave = 0;
            var gaugeAtLeave = -1;
            var bossFightSince = -1.0;
            var fightSince = -1.0;
            while (watch.Elapsed < TimeSpan.FromMinutes(90) && !farmLeft)
            {
                var run = view.RunForCheck!;
                var screen = view.ScreenForCheck;
                if (loras is not null && Directory.Exists(loras) && Directory.EnumerateFiles(loras, "~t*.safetensors").Any()) styleSeen++;
                switch (screen)
                {
                    case "Preparing":
                    {
                        var game = repo.Current()!;
                        var shots = repo.Shots(game.Id, run.RunIndex);
                        var tools = repo.Tools(game.Id);
                        if (repo.Stages(game.Id, run.RunIndex).Count >= RogueMath.Floors) Mark("15 étages écrits");
                        if (tools.Count >= RogueMath.AllyTierSize) Mark("5 alliés nommés");
                        foreach (var s in shots) Mark(LadderPrompts.IsEnemyStage(s.Stage) ? $"image ennemi {s.Stage}" : $"image étage {s.Stage}");
                        foreach (var s in shots.Where(s => s.Zones.Length > 0)) Mark($"points faibles {s.Stage}");
                        if (run.Floor == 1 && run.Room == 0 && run.Phase == RogueRun.Fight && (run.Gold != RogueMath.StartGold || run.Left != run.FightCount))
                            errors.Add("joué pendant la préparation");
                        if (run.Floor == 1 && run.Room == 0 && (tools.Count > 0 || watch.Elapsed > TimeSpan.FromMinutes(15))) Capture("rogue-preparing.png");
                        if (run.IsBoss) { Mark("porte du boss : attend son image"); Capture("rogue-boss-door.png"); }
                        if (watch.Elapsed - lastLog > TimeSpan.FromSeconds(10))
                        {
                            lastLog = watch.Elapsed;
                            var w = Sync.LadderWorker.Instance;
                            File.AppendAllText(Path.Combine(outDir, "progress.txt"),
                                $"{watch.Elapsed:mm\\:ss} floor {run.Floor} room {run.Room} phase {run.Phase} shots {shots.Count} tools {tools.Count} running {w.Running} | {w.Status} | {w.Error}\n");
                        }
                        await Task.Delay(2000);
                        view.RefreshForCheck();
                        break;
                    }
                    case "Fight":
                    {
                        Mark(run.IsBoss ? $"combat : boss de l'étage {run.Floor}" : $"combat : étage {run.Floor} salle {run.Room + 1}");
                        if (run.IsBoss && bossFightSince < 0) bossFightSince = gameTime;
                        if (!run.IsBoss && fightSince < 0) fightSince = gameTime;
                        for (var i = 0; i < steps && view.ScreenForCheck == "Fight"; i++) { view.AutoStep(rng); gameTime += 0.25; }
                        await Task.Delay(40);
                        if (view.ScreenForCheck == "Fight" && view.ZoneVisibleForCheck)
                        {
                            if (!run.IsBoss && gameTime - fightSince > 3) { await Task.Delay(80); if (view.ZoneVisibleForCheck) Capture("rogue-fight.png"); }
                            if (run.IsBoss && gameTime - bossFightSince > 3) { await Task.Delay(80); if (view.ZoneVisibleForCheck) Capture("rogue-boss.png"); }
                        }
                        break;
                    }
                    case "Pick":
                        Mark($"choix d'un passif après la salle {run.Room + 1}");
                        await Task.Delay(400);
                        Capture("rogue-pick.png");
                        report.AppendLine($"offer after floor {run.Floor} room {run.Room + 1}: {string.Join(", ", run.Offer.Select(id => RoguePassives.All[id].Name))} -> {RoguePassives.All[run.Offer[0]].Name}");
                        view.PickFirstForCheck();
                        fightSince = -1;
                        break;
                    case "Reward":
                        Mark("récompense du boss");
                        await Task.Delay(400);
                        Capture("rogue-reward.png");
                        report.AppendLine($"reward: {string.Join(", ", run.Offer)} -> skill {run.Offer[0]}");
                        view.ChooseFirstSkillForCheck();
                        break;
                    case "Farm":
                    {
                        Mark("farm de l'étage 1");
                        for (var i = 0; i < steps && view.ScreenForCheck == "Farm"; i++) { view.AutoStep(rng); gameTime += 0.25; }
                        await Task.Delay(40);
                        if (run.StayKills >= 3) { await Task.Delay(60); Capture("rogue-farm.png"); }
                        if ((run.GaugeLevel != 0 && run.StayKills >= 1) || run.StayKills >= 80)
                        {
                            await Task.Delay(100);
                            Capture("rogue-farm.png");
                            farmKillsAtLeave = run.StayKills;
                            gaugeAtLeave = run.GaugeLevel;
                            view.LeaveFarmForCheck();
                            Mark("farm quitté : étage 2");
                            farmLeft = true;
                        }
                        break;
                    }
                    case "End":
                        Mark(run.Phase == RogueRun.Won ? "run gagnée" : $"run perdue (étage {run.Floor})");
                        await Task.Delay(400);
                        Capture("rogue-end.png");
                        errors.Add($"the scripted player died on floor {run.Floor} room {run.Room + 1} before the farm of floor 1");
                        farmLeft = true;
                        break;
                    default:
                        await Task.Delay(500);
                        view.RefreshForCheck();
                        break;
                }
            }
            if (!farmLeft) errors.Add("timed out before the farm of floor 1 was left");

            await Task.Delay(800);
            view.ShowPicturesForCheck();
            await Task.Delay(1500);
            Capture("rogue-gallery.png");

            var final = view.RunForCheck!;
            var current = repo.Current()!;
            report.AppendLine($"total {watch.Elapsed:mm\\:ss} real, {gameTime:0} s of scripted play");
            report.AppendLine($"run: floor {final.Floor}, room {final.Room}, phase {final.Phase}, life {final.Life:0}/{final.MaxLife:0}, gold {final.Gold:0}, earned {final.Earned:0}, " +
                              $"farm kills {final.FarmKills} (left the farm after {farmKillsAtLeave}, gauge {gaugeAtLeave}), Menace x{final.Menace:0.000}, " +
                              $"click lv {final.ClickLv}, crit lv {final.CritLv}, life lv {final.LifeLv}, allies [{string.Join(",", final.Owned)}], skills [{string.Join(",", final.Skills)}], " +
                              $"reached [{string.Join(",", final.Reached)}], twist « {LadderPrompts.Twists[final.Twist].Name} », currency « {current.Currency} »");
            report.AppendLine("passives: " + string.Join(", ", final.Passives.Select(id => RoguePassives.All[id].Name)));
            report.AppendLine("captured: " + string.Join(", ", captured));
            report.AppendLine(errors.Count == 0 ? "errors: none" : "ERRORS: " + string.Join(" | ", errors));
            foreach (var (what, at) in marks) report.AppendLine($"  {at:mm\\:ss}  {what}");
            foreach (var (what, took) in Sync.LadderWorker.Instance.LastTook) report.AppendLine($"  last {what}: {took.TotalSeconds:0} s");
            report.AppendLine("stages (run 1):");
            foreach (var s in repo.Stages(current.Id, 0))
                report.AppendLine($"  {s.Position}. {s.Name} — enemies {string.Join(" / ", LadderPrompts.Enemies(s.Enemies).Select(e => e.Name))} — {s.Picture}");
            report.AppendLine("allies:");
            foreach (var t in repo.Tools(current.Id)) report.AppendLine($"  {t.Index}. {t.Name} — icon {(t.IconPath.Length > 0 ? "yes" : "no")}");
            report.AppendLine("pictures (run 1):");
            foreach (var s in repo.Shots(current.Id, 0)) report.AppendLine($"  stage {s.Stage}: zones {LadderPrompts.Zones(s.Zones).Count} {s.Zones}");

            // Everything of the game is in the slot folder, keyed and encrypted.
            var slotFolder = AppPaths.SlotFolder(key.SlotId);
            var plain = Directory.EnumerateFiles(slotFolder, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f) != "d" && !Path.GetFileName(f).StartsWith("d-", StringComparison.Ordinal))
                .Count(f => !SlotFile.HasHeader(f));
            report.AppendLine($"slot files not sealed: {plain}");
            report.AppendLine($"style file seen in ComfyUI's loras folder at {styleSeen} of the checks");
            exit = errors.Count == 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            report.AppendLine("FAILED: " + ex);
        }
        finally
        {
            // The run ends so the worker has nothing more to make, then the throw-away slot goes.
            try { view?.AbandonForCheck(); } catch (Exception) { }
            window?.Close();
            for (var i = 0; i < 300 && Sync.LadderWorker.Instance.Running; i++) await Task.Delay(1000);
            var after = ComfyFiles(comfy);
            report.AppendLine($"new files left in ComfyUI input/output/temp/loras: {after.Except(before).Count()}");
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var wiped = SlotSpace.WipeLocal(key.SlotId);
            report.AppendLine($"throw-away slot deleted: {wiped && !Directory.Exists(AppPaths.SlotFolder(key.SlotId))}");
            try { File.WriteAllText(Path.Combine(outDir, "check.txt"), report.ToString()); } catch (IOException) { }
            Shutdown(exit);
        }
    }

    private static HashSet<string> ComfyFiles(string? dir)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(dir)) return set;
        foreach (var sub in new[] { @"ComfyUI\input", @"ComfyUI\output", @"ComfyUI\temp", @"ComfyUI\models\loras" })
        {
            var folder = Path.Combine(dir, sub);
            if (Directory.Exists(folder)) foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) set.Add(f);
        }
        return set;
    }
}
