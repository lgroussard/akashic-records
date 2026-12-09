using System.IO;
using System.Windows;
using AkashicRecords.App.Sync;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Views;

// "Agrandir ×4" on one picture already in the app (a row of Photo, JournalPhoto, RefImage or CanvasElement): the hub
// upscales it and adds the result as a new row next to the original, which arrives at a later sync. Once that row and
// its file are here, « La version ×4 est arrivée · Voir » shows at the foot of the window (UndoToast). A picture that
// already is a ×4 result is not offered the button (the hub refuses it anyway).
public static class UpscaleAction
{
    public const string Label = "Agrandir ×4";
    public const string Confirmation = "Envoyée à l'agrandissement : la version ×4 arrivera à côté de l'original d'ici 2 minutes environ (plus vite si un PC s'en charge). Un message le dira.";

    /// <summary>Only offered when this computer is paired with the hub.</summary>
    // In a profile slot, done on this computer itself (in memory), never through the hub's queue.
    public static bool Available => AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot ? SlotCompute.UpscaleAvailable : SyncService.Instance.Settings.IsPaired;

    private static readonly System.Text.RegularExpressions.Regex UpscaledName =
        new(@"-x4(-\d+)?\.jpg$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>A file made by upscaling (« …-x4.jpg », « …-x4-2.jpg », or an edit of one): the hub's own rule.</summary>
    public static bool IsUpscaled(string? path) => !string.IsNullOrEmpty(path) && UpscaledName.IsMatch(RootName(Path.GetFileName(path)));

    // A file name up to the editor's marker (« abc.jpg.edit-1a2b3c4d.jpg » → « abc.jpg »), as the hub cuts it.
    private static string RootName(string name)
    {
        var at = name.IndexOf(".edit-", StringComparison.OrdinalIgnoreCase);
        return at > 0 ? name[..at] : name;
    }

    /// <summary>
    /// Sends the request with `control` disabled meanwhile, then says how it went: through `report` when the view has
    /// its own feedback line, otherwise in a message box.
    /// </summary>
    public static async Task RequestAsync(UIElement? control, string table, long localId, Action<string>? report = null)
    {
        if (control is not null) control.IsEnabled = false;
        string message;
        try
        {
            if (AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot) message = await SlotCompute.Instance.UpscaleAsync(table, localId);
            else
            {
                var watch = ArrivalWatch.Start(table, localId);
                try { await ComputeService.Instance.RequestFromAsync(table, localId); }
                catch { watch?.Stop(); throw; }
                message = Confirmation;
            }
        }
        catch (HubException ex)
        {
            message = ex.Message;
        }
        catch (Exception ex)
        {
            // Called from click handlers: anything unexpected is said, never left to crash the app.
            message = "L'agrandissement n'a pas pu être demandé : " + ex.Message;
        }
        finally
        {
            if (control is not null) control.IsEnabled = true;
        }
        if (report is not null) report(message);
        else
        {
            var owner = control is DependencyObject d ? Window.GetWindow(d) : null;
            if (owner is not null) MessageBox.Show(owner, message, Label);
            else MessageBox.Show(message, Label);
        }
    }

    // Watches the syncs for the ×4 row of one original: a row of the same table named after it (« name-x4….jpg ») that
    // was not there when asked, with its file arrived. Gives up after 30 minutes.
    private sealed class ArrivalWatch
    {
        private readonly string _table;
        private readonly string _pattern;
        private readonly HashSet<long> _before;
        private readonly DateTime _until = DateTime.Now.AddMinutes(30);
        private bool _stopped;

        private ArrivalWatch(string table, string pattern, HashSet<long> before)
        {
            _table = table;
            _pattern = pattern;
            _before = before;
        }

        public static ArrivalWatch? Start(string table, long localId)
        {
            if (!ComputeService.InPlaceKinds.Contains(table)) return null;
            try
            {
                using var c = new SqliteConnectionFactory().CreateOpenConnection();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"SELECT ImagePath FROM \"{table}\" WHERE Id = $id";
                cmd.Parameters.AddWithValue("$id", localId);
                if (cmd.ExecuteScalar() is not string path || path.Length == 0) return null;
                var stem = Path.GetFileNameWithoutExtension(RootName(Path.GetFileName(path.Replace('\\', '/'))));
                var watch = new ArrivalWatch(table, stem + "-x4%", new HashSet<long>());
                foreach (var (id, _) in watch.Matches()) watch._before.Add(id);
                SyncService.Instance.DataChanged += watch.OnDataChanged;
                return watch;
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                return null;
            }
        }

        public void Stop()
        {
            _stopped = true;
            SyncService.Instance.DataChanged -= OnDataChanged;
        }

        private List<(long Id, string Path)> Matches()
        {
            var found = new List<(long, string)>();
            using var c = new SqliteConnectionFactory().CreateOpenConnection();
            using var cmd = c.CreateCommand();
            // Matched on the file name only (any folder, either slash).
            cmd.CommandText = $"SELECT Id, ImagePath FROM \"{_table}\" WHERE replace(ImagePath, '\\', '/') LIKE '%/' || $p OR ImagePath LIKE $p";
            cmd.Parameters.AddWithValue("$p", _pattern);
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (!r.IsDBNull(1)) found.Add((r.GetInt64(0), r.GetString(1)));
            return found;
        }

        private void OnDataChanged(SyncReport _)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_stopped) return;
                if (DateTime.Now > _until) { Stop(); return; }
                List<(long Id, string Path)> fresh;
                try { fresh = Matches().Where(m => !_before.Contains(m.Id) && UpscaledName.IsMatch(RootName(Path.GetFileName(m.Path)))).ToList(); }
                catch (Microsoft.Data.Sqlite.SqliteException) { return; }
                if (fresh.FirstOrDefault(m => DataFiles.Exists(MediaStorage.ResolveFullPath(m.Path))) is not { Path: not null } arrived) return;
                Stop();
                var kind = _table switch { "Photo" => SearchResultKind.Photo, "RefImage" => SearchResultKind.RefImage, _ => (SearchResultKind?)null };
                if (kind is { } k && Application.Current.MainWindow is MainWindow main)
                    UndoToast.Show("La version ×4 est arrivée.", "Voir", () =>
                        main.NavigateToSearchResult(new SearchResult(k, k == SearchResultKind.Photo ? "Archives" : "Journaux", "", "", (int)arrived.Id, null, null)), 20);
                else
                    UndoToast.Show("La version ×4 est arrivée, à côté de l'original.", "OK", () => { }, 20);
            });
        }
    }
}
