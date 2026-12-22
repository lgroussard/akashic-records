using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Views;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;
using SkiaSharp;

namespace AkashicRecords.App.Sync;

/// <summary>
/// The AI edits and the ×4 upscales inside a profile slot, done on this computer only, in memory:
///  - the picture is read decrypted into memory (from the hub's keyed store), handed to ComfyUI so that nothing stays
///    there (ComfyUi.RunAsync without a job id) or to the upscaler (ComputeService.UpscaleInMemoryAsync);
///  - the result is stored as any file of the slot (keyed, encrypted, sent to the hub then gone from this disk), and
///    the row changes as with « Enregistrer » (an edit) or gets a copy next to it (×4), so the slot's sync carries it;
///  - nothing is logged, no preview or cache is written in the usual places.
/// Requests left by the phone in the slot's store (SealedJobs) are done the same way when this computer is opened on
/// the same slot: <see cref="PollAsync"/> runs after every pass of the slot's sync.
/// </summary>
public sealed class SlotCompute
{
    public static SlotCompute Instance { get; } = new();

    private readonly SemaphoreSlim _jobsGate = new(1, 1);
    // Requests this computer could not do in this run (unchanged since): not tried again at every pass.
    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
    // Requests done and filed in this run whose deletion from the store failed (hub away): only the deletion is tried
    // again, so the work is never filed twice (no duplicate photos, edits or copies).
    private readonly HashSet<string> _filed = new(StringComparer.Ordinal);

    /// <summary>AI edits in this slot: this computer's ComfyUI has what they need.</summary>
    public static bool EditsAvailable => AppPaths.InSlot && ComfyUi.Instance.Available;

    /// <summary>×4 in this slot: the upscaler runs here (its model is here, or comes from the hub).</summary>
    public static bool UpscaleAvailable => AppPaths.InSlot;

    // ------------------------------------------------------------------ asked on this computer

    /// <summary>An edit asked in the editor here: done now, the picture changes by itself when it is ready. Says
    /// how it went (in the slot's own window, nowhere else).</summary>
    public async Task EditAsync(Window? owner, string table, int id, ImageAiRequest ai)
    {
        try
        {
            var path = ImageEditing.CurrentPath(table, id) ?? throw new InvalidOperationException("Cette image n'existe plus.");
            var run = Task.Run(async () =>
            {
                var picture = MediaStorage.ReadAllBytes(path);
                try
                {
                    return await ComfyUi.Instance.RunAsync(
                        new ComfyUi.EditInput(ai.Kind, picture, ai.Prompt, ai.MaskPng, ai.MaskText, ai.Erase, ai.Tries, ai.Engine, ai.HidePng, ai.KeepColors), null);
                }
                finally { CryptographicOperations.ZeroMemory(picture); }
            });
            Say(owner, "Modification en cours sur ce PC : l'image changera d'elle-même d'ici une à deux minutes"
                       + (ai.Tries > 1 ? $", puis tu choisiras parmi les {ai.Tries} versions." : ".")
                       // The game may be finishing a step of its preparation: this edit goes right after it.
                       + (ComfyUi.Instance.HeldByBackground ? " La carte graphique finit d'abord une étape du jeu, ta modification passe juste après." : ""));
            var versions = await run;
            var kept = versions.Count == 1 ? versions[0] : Choose(owner, versions);
            if (kept is not null) Store(table, id, kept);
            foreach (var v in versions) CryptographicOperations.ZeroMemory(v);
        }
        catch (Exception ex)
        {
            Say(owner, "La modification n'a pas pu se faire : " + ex.Message);
        }
    }

    /// <summary>×4 asked here: done now, the copy appears next to the original. Returns the line to show.</summary>
    public async Task<string> UpscaleAsync(string table, long id)
    {
        try
        {
            var path = ImageEditing.CurrentPath(table, (int)id) ?? throw new InvalidOperationException("Cette image n'existe plus.");
            await UpscaleRowAsync(table, (int)id, path);
            return "La version ×4 est à côté de l'original.";
        }
        catch (Exception ex)
        {
            return "L'agrandissement n'a pas pu se faire : " + ex.Message;
        }
    }

    private static async Task UpscaleRowAsync(string table, int id, string path)
    {
        if (AlreadyUpscaled(path)) throw new InvalidOperationException("Cette image est déjà agrandie : l'agrandir encore n'ajouterait presque rien.");
        var picture = await Task.Run(() => MediaStorage.ReadAllBytes(path));
        var png = await ComputeService.Instance.UpscaleInMemoryAsync(picture);
        CryptographicOperations.ZeroMemory(picture);
        var jpeg = await Task.Run(() => Jpeg(png));
        CryptographicOperations.ZeroMemory(png);
        AddBeside(table, id, path, jpeg);
        CryptographicOperations.ZeroMemory(jpeg);
        SyncService.Instance.NotifyLocalChange();
    }

    // ------------------------------------------------------------------ left by the phone

    /// <summary>
    /// The requests waiting in the slot's store: each one this computer can do is done (as above), its result stored,
    /// then the request is deleted; one that fails is written back with its error for the phone to show. A request
    /// for a row not yet here waits for a later pass. Never throws.
    /// </summary>
    public async Task PollAsync(CacheClient hub)
    {
        if (!AppPaths.InSlot || !await _jobsGate.WaitAsync(0)) return;
        try
        {
            foreach (var o in SealedJobs.Select(await hub.ListAsync()))
            {
                if (_skipped.Contains(o.Name + o.Hash)) continue;
                if (_filed.Contains(o.Name)) { await hub.DeleteAsync(o.Name); _filed.Remove(o.Name); continue; }
                var bytes = await hub.GetAsync(o.Name);
                if (bytes is null || SealedJobs.Open(hub.Keys, o.Name, bytes) is not { } job || job.Error is not null)
                {
                    _skipped.Add(o.Name + o.Hash);
                    continue;
                }
                var edit = job.Kind is "edit" or "restore";
                if ((edit || job.Kind == "generate") && !ComfyUi.Instance.Available) continue; // another computer of the slot may have it
                if (job.Kind == "generate")
                {
                    // A picture made from a sentence (the phone): its versions go into the album as new photos, or
                    // with no album (« Tout ») when the phone asked from there (sync_id empty).
                    int? album = null;
                    if (!string.IsNullOrEmpty(job.SyncId))
                    {
                        album = AlbumIdOf(job.SyncId);
                        if (album is null) continue; // the album has not come yet
                    }
                    try
                    {
                        if (StyleTrainer.Busy) continue; // the graphics card trains a style: later
                        var w = job.Width is >= 256 and <= 2048 ? job.Width / 32 * 32 : 896;
                        var h = job.Height is >= 256 and <= 2048 ? job.Height / 32 * 32 : 1152;
                        var pictures = await Task.Run(() => ComfyUi.Instance.GenerateAsync(job.Prompt ?? "", w, h, Math.Clamp(job.Tries, 1, 4)));
                        var photos = new PhotoRepository(new SqliteConnectionFactory());
                        foreach (var png in pictures)
                        {
                            var relative = new MediaStorage().ImportArchiveFromBytes(png, ".png");
                            photos.Add(new AkashicRecords.Domain.Photo { ImagePath = relative, Title = "Générée", Description = job.Prompt ?? "", AlbumId = album, ImportedAt = DateTime.Now });
                            CryptographicOperations.ZeroMemory(png);
                        }
                        SyncService.Instance.NotifyLocalChange();
                        _filed.Add(o.Name);
                        await hub.DeleteAsync(o.Name);
                        _filed.Remove(o.Name);
                    }
                    catch (HubException) { throw; }
                    catch (Exception ex) { await SealedJobs.PutAsync(hub, job with { Error = ex.Message }); }
                    continue;
                }
                if (LocalIdOf(job.Table, job.SyncId) is not { } localId) continue; // the row has not come yet
                try
                {
                    var path = ImageEditing.CurrentPath(job.Table, localId) ?? throw new InvalidOperationException("Cette image n'existe plus.");
                    if (edit)
                    {
                        var picture = await Task.Run(() => MediaStorage.ReadAllBytes(path));
                        byte[]? Png(string? base64) => string.IsNullOrEmpty(base64) ? null : Convert.FromBase64String(base64);
                        var versions = await Task.Run(() => ComfyUi.Instance.RunAsync(
                            new ComfyUi.EditInput(job.Kind, picture, job.Prompt, Png(job.Mask), job.MaskText, job.Erase, 1, job.Engine ?? "kontext", Png(job.Hide)), null));
                        CryptographicOperations.ZeroMemory(picture);
                        Store(job.Table, localId, versions[0]);
                        foreach (var v in versions) CryptographicOperations.ZeroMemory(v);
                    }
                    else if (job.Kind == "upscale") await UpscaleRowAsync(job.Table, localId, path);
                    else throw new InvalidOperationException("Demande inconnue.");
                    _filed.Add(o.Name);
                    await hub.DeleteAsync(o.Name);
                    _filed.Remove(o.Name);
                }
                catch (HubException) { throw; }
                catch (Exception ex)
                {
                    await SealedJobs.PutAsync(hub, job with { Error = ex.Message });
                }
            }
        }
        catch (HubException) { /* hub away: the requests wait for the next pass */ }
        catch (Exception) { /* never let a request break the slot's sync */ }
        finally
        {
            _jobsGate.Release();
        }
    }

    /// <summary>The row's id here for its id in the slot's sync, or null when it has not arrived.</summary>
    private static int? AlbumIdOf(string syncId)
    {
        using var c = new SqliteConnectionFactory().CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT local_id FROM sync_map WHERE entity_type = 'PhotoAlbum' AND sync_id = $s AND deleted = 0 LIMIT 1";
        cmd.Parameters.AddWithValue("$s", syncId);
        try { return cmd.ExecuteScalar() is long id ? (int)id : null; }
        catch (Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    private static int? LocalIdOf(string table, string syncId)
    {
        if (!ImageEditing.EditableTables.Contains(table)) return null;
        using var c = new SqliteConnectionFactory().CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT local_id FROM sync_map WHERE entity_type = $t AND sync_id = $s AND deleted = 0 LIMIT 1";
        cmd.Parameters.AddWithValue("$t", table);
        cmd.Parameters.AddWithValue("$s", syncId);
        try { return cmd.ExecuteScalar() is long id ? (int)id : null; }
        catch (Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    // ------------------------------------------------------------------ results

    /// <summary>An AI result (PNG) made the row's new edit, as a JPEG like every picture of the app.</summary>
    private static void Store(string table, int id, byte[] png)
    {
        var jpeg = Jpeg(png);
        try
        {
            if (ImageEditing.StoreEdit(table, id, jpeg) is null) throw new InvalidOperationException("Cette image n'existe plus.");
        }
        finally { CryptographicOperations.ZeroMemory(jpeg); }
        SyncService.Instance.NotifyLocalChange();
    }

    internal static byte[] Jpeg(byte[] png)
    {
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidOperationException("Résultat illisible.");
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, ImageEditing.JpegQuality) ?? throw new InvalidOperationException("Encodage JPEG impossible.");
        return data.ToArray();
    }

    private static readonly System.Text.RegularExpressions.Regex Upscaled = new(@"-x4(-\d+)?\.jpg$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool AlreadyUpscaled(string path) => Upscaled.IsMatch(ImageEditing.RootName(Path.GetFileName(path.Replace('\\', '/'))));

    /// <summary>
    /// The ×4 copy next to its original, as the hub does outside a slot (ComputeAttach.Add): a file named after the
    /// picture's first name with "-x4", and a new row copied from the original (same album, entry, board or canvas).
    /// </summary>
    private static void AddBeside(string table, int id, string path, byte[] jpeg)
    {
        var cut = path.LastIndexOfAny(['/', '\\']);
        var folder = cut >= 0 ? path[..(cut + 1)] : "";
        var baseName = Path.GetFileNameWithoutExtension(ImageEditing.RootName(path[(cut + 1)..]));
        var newPath = folder + baseName + "-x4.jpg";
        for (var i = 2; DataFiles.Exists(MediaStorage.ResolveFullPath(newPath)); i++) newPath = folder + baseName + $"-x4-{i}.jpg";
        MediaStorage.WriteBytes(newPath, jpeg);

        using var c = new SqliteConnectionFactory().CreateOpenConnection();
        var columns = new List<string>();
        using (var info = c.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table});";
            using var r = info.ExecuteReader();
            while (r.Read()) if (!string.Equals(r.GetString(1), "Id", StringComparison.OrdinalIgnoreCase)) columns.Add(r.GetString(1));
        }
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        using (var read = c.CreateCommand())
        {
            read.CommandText = $"SELECT {string.Join(", ", columns.Select(q => $"\"{q}\""))} FROM {table} WHERE Id = $id;";
            read.Parameters.AddWithValue("$id", id);
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("L'original a été supprimé entre-temps.");
            for (var i = 0; i < columns.Count; i++) values[columns[i]] = r.IsDBNull(i) ? null : r.GetValue(i);
        }
        values["ImagePath"] = newPath;
        var now = DateTime.Now.ToString("O");
        switch (table)
        {
            case "Photo":
                values["ImportedAt"] = now;
                // Linked to the photo it came from (« Autres versions »).
                if (values.ContainsKey("VersionOfId")) values["VersionOfId"] = (long)id;
                break;
            case "RefImage":
                if (values.ContainsKey("CreatedAt")) values["CreatedAt"] = now;
                if (values.GetValueOrDefault("Width") is long w) values["Width"] = w * AkashicRecords.Hub.OnnxUpscaler.Scale;
                if (values.GetValueOrDefault("Height") is long h) values["Height"] = h * AkashicRecords.Hub.OnnxUpscaler.Scale;
                if (values.GetValueOrDefault("Title") is string { Length: > 0 } title) values["Title"] = title + " (×4)";
                break;
            case "CanvasElement":
                // Beside the original on the canvas, same size on screen.
                var x = values.GetValueOrDefault("X") is { } xv ? Convert.ToDouble(xv) : 0;
                var width = values.GetValueOrDefault("Width") is { } wv ? Convert.ToDouble(wv) : 200;
                values["X"] = x + width + 24;
                break;
        }
        using var insert = c.CreateCommand();
        insert.CommandText = $"INSERT INTO {table} ({string.Join(", ", columns.Select(q => $"\"{q}\""))}) VALUES ({string.Join(", ", columns.Select((_, i) => "$p" + i))});";
        for (var i = 0; i < columns.Count; i++) insert.Parameters.AddWithValue("$p" + i, values[columns[i]] ?? DBNull.Value);
        insert.ExecuteNonQuery();
        _ = SyncService.Instance.RunAsync();
    }

    // ------------------------------------------------------------------ the slot's own windows

    /// <summary>Several versions, shown side by side (from memory): the one clicked is kept; null when closed.</summary>
    private static byte[]? Choose(Window? owner, List<byte[]> versions)
    {
        Brush? Find(string key) => Application.Current.TryFindResource(key) as Brush;
        var dialog = new Window
        {
            Title = "Garder une version",
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Width = 1100, Height = 700,
            ShowInTaskbar = false,
            Background = Find("AppBgBrush") ?? Brushes.White,
            Foreground = Find("TextBrush") ?? Brushes.Black,
        };
        byte[]? kept = null;
        var grid = new UniformGrid { Columns = Math.Min(versions.Count, 2), Margin = new Thickness(8) };
        foreach (var version in versions)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(version, writable: false);
            image.DecodePixelWidth = 1000;
            image.EndInit();
            image.Freeze();
            var button = new Button
            {
                Content = new Image { Source = image, Stretch = Stretch.Uniform },
                Margin = new Thickness(6), Padding = new Thickness(4), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Garder celle-ci",
            };
            var chosen = version;
            button.Click += (_, _) => { kept = chosen; dialog.DialogResult = true; };
            grid.Children.Add(button);
        }
        var stack = new DockPanel();
        var hint = new TextBlock { Text = "Clique sur la version à garder (fermer : aucune).", Margin = new Thickness(14, 10, 14, 0) };
        DockPanel.SetDock(hint, Dock.Top);
        stack.Children.Add(hint);
        stack.Children.Add(grid);
        dialog.Content = stack;
        return dialog.ShowDialog() == true ? kept : null;
    }

    private static void Say(Window? owner, string message)
    {
        if (owner is not null) MessageBox.Show(owner, message, ImageEditing.EditLabel);
        else MessageBox.Show(message, ImageEditing.EditLabel);
    }
}
