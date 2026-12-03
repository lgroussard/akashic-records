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

// Headless check of the Ladder, end to end: `--ladder-check <outDir> [speed]` makes a throw-away profile slot in this
// exe's folder (random passphrase, never shown), starts a game with a neutral test theme, lets the real AI work run
// with game time sped up, captures the setup, game and gallery screens into outDir, writes what happened
// (check.txt), then deletes the throw-away slot. Like the captures, it runs beside the normal app.
public partial class App
{
    private const string CheckSubject = "Un gâteau : du simple biscuit sec à la pièce montée géante de concours";
    private const string CheckTheme = "Cuisine : de la petite cuillère au grand chef étoilé";

    private async void RunLadderCheck(string outDir, double speed)
    {
        var report = new StringBuilder();
        var exit = 1;
        var key = ProfileSlotKey.Derive("check " + Guid.NewGuid().ToString("N"));
        Window? window = null;
        var comfy = Sync.ComfyUi.Instance.Dir;
        var before = ComfyFiles(comfy);
        try
        {
            Directory.CreateDirectory(outDir);
            ProfileSlotSession.Enter(key);
            new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
            Views.LadderView.Speed = speed;
            Sync.ComfyUi.ShareRunningForCheck = true;
            report.AppendLine($"speed x{speed}");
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

            var view = new Views.LadderView(new ConfigService().Load());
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
            CaptureElement(desk, Path.Combine(outDir, "ladder-setup.png"));

            var watch = Stopwatch.StartNew();
            view.StartGame(CheckSubject + ", " + styleName, CheckTheme + ", " + styleName, "");
            var waitingCaptured = false;
            var preparingCaptured = false;
            var marks = new SortedDictionary<string, TimeSpan>();
            while (watch.Elapsed < TimeSpan.FromMinutes(60))
            {
                await Task.Delay(2000);
                var state = view.StateForCheck!;
                if (loras is not null && Directory.Exists(loras) && Directory.EnumerateFiles(loras, "~t*.safetensors").Any()) styleSeen++;
                var shots = view.ShotCount(state.Round);
                var (icons, tools) = view.IconCount();
                if (shots >= 1) marks.TryAdd("image 1", watch.Elapsed);
                for (var k = 2; k <= shots; k++) marks.TryAdd($"image {k}", watch.Elapsed);
                if (tools > 0) marks.TryAdd("outils", watch.Elapsed);
                if (icons == tools && tools > 0) marks.TryAdd("icônes", watch.Elapsed);
                // Before the game is ready nothing may be played; the preparation screen is captured once tools exist.
                if (!view.ReadyForCheck)
                {
                    if (state.Earned > 0 || state.Clicks > 0) marks.TryAdd("ERREUR : joué pendant la préparation", watch.Elapsed);
                    if (tools > 0 && !preparingCaptured)
                    {
                        CaptureElement(desk, Path.Combine(outDir, "ladder-preparing.png"));
                        preparingCaptured = true;
                    }
                }
                else marks.TryAdd("partie lancée", watch.Elapsed);
                var reached = LadderMath.StageReached(state);
                if (!waitingCaptured && shots >= 1 && reached > shots)
                {
                    CaptureElement(desk, Path.Combine(outDir, "ladder-game-waiting.png"));
                    waitingCaptured = true;
                }
                if (shots >= 4 && reached >= 4 && icons == tools && tools > 0) break;
                var w = Sync.LadderWorker.Instance;
                File.AppendAllText(Path.Combine(outDir, "progress.txt"),
                    $"{watch.Elapsed:mm\\:ss} reached {reached} pictures {shots} tools {tools} icons {icons} running {w.Running} | {w.Status} | {w.Error}\n");
            }
            await Task.Delay(1500);
            CaptureElement(desk, Path.Combine(outDir, "ladder-game.png"));
            view.ShowGalleryForCheck();
            await Task.Delay(1500);
            CaptureElement(desk, Path.Combine(outDir, "ladder-gallery.png"));

            var final = view.StateForCheck!;
            var repo = new LadderRepository(new SqliteConnectionFactory());
            var game = repo.Current()!;
            report.AppendLine($"total {watch.Elapsed:mm\\:ss}; round {final.Round + 1}, stage reached {LadderMath.StageReached(final)}, " +
                              $"pictures {view.ShotCount(final.Round)}, icons {view.IconCount()}, currency « {game.Currency} »");
            foreach (var (what, at) in marks) report.AppendLine($"  {what} ready at {at:mm\\:ss}");
            foreach (var (what, took) in Sync.LadderWorker.Instance.LastTook) report.AppendLine($"  last {what}: {took.TotalSeconds:0} s");
            report.AppendLine("stages:");
            foreach (var s in repo.Stages(game.Id)) report.AppendLine($"  {s.Position}. {s.Name} — {s.Picture}");
            report.AppendLine("tools:");
            foreach (var t in repo.Tools(game.Id)) report.AppendLine($"  {t.Index}. {t.Name} — {t.Icon}");

            // Everything of the game is in the slot folder, keyed and encrypted.
            var slotFolder = AppPaths.SlotFolder(key.SlotId);
            var plain = Directory.EnumerateFiles(slotFolder, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f) != "d" && !Path.GetFileName(f).StartsWith("d-", StringComparison.Ordinal))
                .Count(f => !SlotFile.HasHeader(f));
            report.AppendLine($"slot files not sealed: {plain}");
            report.AppendLine($"style file seen in ComfyUI's loras folder at {styleSeen} of the 2 s checks");
            var after = ComfyFiles(comfy);
            report.AppendLine($"new files left in ComfyUI input/output/temp/loras: {after.Except(before).Count()}");
            exit = 0;
        }
        catch (Exception ex)
        {
            report.AppendLine("FAILED: " + ex);
        }
        finally
        {
            window?.Close();
            for (var i = 0; i < 300 && Sync.LadderWorker.Instance.Running; i++) await Task.Delay(1000);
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
