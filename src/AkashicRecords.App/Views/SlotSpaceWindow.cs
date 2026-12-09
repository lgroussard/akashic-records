using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Espace », in a profile slot only (settings): what the slot holds, on the hub and on this disk, the memory cache;
/// photos, videos and journal entries removed for good; « Vider le cache »; and « Détruire », which ends the whole
/// slot (SlotSpace). Nothing here is written anywhere but in the slot.
/// </summary>
public sealed class SlotSpaceWindow : Window
{
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 0, 0, 12) };
    private readonly ComboBox _kind = new() { Width = 180, Margin = new Thickness(0, 0, 12, 0) };
    private readonly StackPanel _rows = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 0) };
    private readonly Button _delete;
    private readonly Button _clear;
    private readonly Button _selectAll;
    private readonly PasswordBox _again = new() { Width = 260, Padding = new Thickness(8, 6, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _understood;
    private readonly Button _destroy;
    private readonly HashSet<(SlotSpace.Kind, int)> _selected = new();
    private List<SlotSpace.Item> _items = new();
    private bool _busy;

    /// <summary>True when the slot was destroyed: the caller leaves it (back to the default root).</summary>
    public bool Destroyed { get; private set; }

    public static bool Open(Window owner)
    {
        if (!AppPaths.InSlot) return false;
        var window = new SlotSpaceWindow { Owner = owner, Topmost = owner.Topmost };
        window.ShowDialog();
        return window.Destroyed;
    }

    private SlotSpaceWindow()
    {
        Title = "Espace";
        Width = 760;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");
        _summary.Foreground = Brush("TextBrush");
        _status.Foreground = Brush("TextMutedBrush");

        _delete = new Button { Content = "Supprimer…", Style = Pill("PrimaryPillButtonStyle"), IsEnabled = false };
        _clear = new Button { Content = "Vider le cache", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        _selectAll = new Button { Content = "Tout sélectionner", Style = Pill("SecondaryPillButtonStyle") };
        _delete.Click += async (_, _) => await DeleteSelectedAsync();
        _clear.Click += async (_, _) => await ClearCacheAsync();
        _selectAll.Click += (_, _) => ToggleAllShown();

        foreach (var (label, kind) in new[] { ("Photos", SlotSpace.Kind.Photos), ("Vidéos", SlotSpace.Kind.Videos), ("Entrées du journal", SlotSpace.Kind.JournalPictures) })
            _kind.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
        _kind.SelectionChanged += (_, _) => ShowRows();

        var heading = new TextBlock { Text = "Espace", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
        var listBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        DockPanel.SetDock(_kind, Dock.Left);
        DockPanel.SetDock(_selectAll, Dock.Left);
        listBar.Children.Add(_kind);
        listBar.Children.Add(_selectAll);

        var actions = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
        DockPanel.SetDock(_delete, Dock.Right);
        DockPanel.SetDock(_clear, Dock.Right);
        actions.Children.Add(_delete);
        actions.Children.Add(_clear);
        actions.Children.Add(_status);

        // « Détruire »: the passphrase typed again (the same slot, checked by its keys) and a box ticked by hand.
        _understood = new CheckBox
        {
            Foreground = Brush("TextBrush"), Margin = new Thickness(0, 8, 0, 8),
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, MaxWidth = 640,
                Text = "J'ai compris : tout ce profil est effacé, sur cet ordinateur, sur le serveur et sur l'autre appareil. Rien ne pourra être récupéré.",
            },
        };
        _destroy = new Button { Content = "Détruire définitivement", Style = Pill("PrimaryPillButtonStyle"), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
        _understood.Checked += (_, _) => UpdateDestroy();
        _understood.Unchecked += (_, _) => UpdateDestroy();
        _again.PasswordChanged += (_, _) => UpdateDestroy();
        _again.Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x45));
        _again.Foreground = Brushes.White;
        _destroy.Click += async (_, _) => await DestroyAsync();
        var destroyPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        destroyPanel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 8),
            Text = "Efface tout ce profil, irréversiblement : ce qui est sur le serveur, puis ce qui est sur cet ordinateur. Le serveur doit être joignable. " +
                   "Retape la phrase de ce profil pour confirmer.",
        });
        destroyPanel.Children.Add(_again);
        destroyPanel.Children.Add(_understood);
        destroyPanel.Children.Add(_destroy);
        var destroyBox = new Expander
        {
            Header = new TextBlock { Text = "Détruire ce profil", FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush") },
            Content = destroyPanel, Margin = new Thickness(0, 14, 0, 0), Foreground = Brush("TextBrush"),
        };
        destroyBox.Collapsed += (_, _) => { _again.Clear(); _understood.IsChecked = false; };

        var bottom = new StackPanel();
        bottom.Children.Add(actions);
        bottom.Children.Add(destroyBox);

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(_summary, Dock.Top);
        DockPanel.SetDock(listBar, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(heading);
        root.Children.Add(_summary);
        root.Children.Add(listBar);
        root.Children.Add(bottom);
        root.Children.Add(new Border
        {
            BorderBrush = Brush("BorderStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows },
        });
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) { e.Handled = true; Close(); } };
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Loaded += async (_, _) =>
        {
            _kind.SelectedIndex = 0;
            await ReloadAsync();
        };
    }

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    private static Style Pill(string key) => (Style)Application.Current.FindResource(key);

    // ---- what is there

    private async Task ReloadAsync()
    {
        var (usage, items) = await Task.Run(() => (SlotSpace.Measure(), SlotSpace.Items()));
        _items = items;
        _selected.RemoveWhere(s => !_items.Any(i => (i.Kind, i.Id) == s));
        _summary.Text = Summary(usage);
        ShowRows();
    }

    private static string Summary(SlotSpace.Usage usage)
    {
        var sync = Sync.SyncService.Instance;
        var lines = new List<string>();
        foreach (var k in usage.Kinds)
        {
            if (k.OnHub + k.Waiting == 0) continue;
            var line = $"{KindName(k.Kind)} : {k.OnHub} sur le serveur ({Size(k.HubBytes)})";
            if (k.Waiting > 0) line += $", {k.Waiting} en attente ici ({Size(k.WaitingBytes)})";
            lines.Add(line);
        }
        if (lines.Count == 0) lines.Add("Aucun fichier.");
        lines.Add("");
        lines.Add($"Sur ce disque : {Size(usage.FolderBytes)}, dont la base {Size(usage.DatabaseBytes)}.");
        lines.Add($"En mémoire : {usage.MemoryObjects} fichier(s), {Size(usage.MemoryBytes)}.");
        lines.Add(sync.SlotHubGone ? "Serveur : ce profil n'y est plus, tout reste sur cet ordinateur."
            : sync.SlotHub is null ? "Serveur : non relié, les fichiers attendent ici."
            : SlotObjects.Offline ? "Serveur : injoignable pour l'instant." : "Serveur : relié.");
        return string.Join("\n", lines);
    }

    private static string KindName(SlotSpace.Kind kind) => kind switch
    {
        SlotSpace.Kind.Photos => "Photos",
        SlotSpace.Kind.Videos => "Vidéos",
        SlotSpace.Kind.JournalPictures => "Photos du journal",
        SlotSpace.Kind.Books => "Livres",
        _ => "Autres",
    };

    internal static string Size(long bytes)
    {
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        if (bytes < 1024 * 1024) return string.Format(fr, "{0:0} Ko", Math.Ceiling(bytes / 1024.0));
        if (bytes < 1024L * 1024 * 1024) return string.Format(fr, "{0:0.0} Mo", bytes / (1024.0 * 1024));
        return string.Format(fr, "{0:0.00} Go", bytes / (1024.0 * 1024 * 1024));
    }

    private SlotSpace.Kind ShownKind => (_kind.SelectedItem as ComboBoxItem)?.Tag is SlotSpace.Kind k ? k : SlotSpace.Kind.Photos;

    private IEnumerable<SlotSpace.Item> Shown => _items.Where(i => i.Kind == ShownKind);

    private void ShowRows()
    {
        _rows.Children.Clear();
        foreach (var item in Shown)
        {
            var key = (item.Kind, item.Id);
            var text = item.Label.Length > 0 ? item.Label : "(sans titre)";
            if (item.Date.Length > 0) text += " · " + item.Date;
            if (item.Kind == SlotSpace.Kind.JournalPictures) text += $" · {item.Files} photo(s)";
            text += " · " + Size(item.Bytes);
            var box = new CheckBox
            {
                IsChecked = _selected.Contains(key), Foreground = Brush("TextBrush"), Margin = new Thickness(0, 3, 0, 3),
                Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            box.Checked += (_, _) => { _selected.Add(key); UpdateStatus(); };
            box.Unchecked += (_, _) => { _selected.Remove(key); UpdateStatus(); };
            _rows.Children.Add(box);
        }
        if (_rows.Children.Count == 0) _rows.Children.Add(new TextBlock { Text = "Rien ici.", Foreground = Brush("TextMutedBrush") });
        UpdateStatus();
    }

    private void ToggleAllShown()
    {
        var shown = Shown.Select(i => (i.Kind, i.Id)).ToList();
        if (shown.All(_selected.Contains)) shown.ForEach(s => _selected.Remove(s));
        else shown.ForEach(s => _selected.Add(s));
        ShowRows();
    }

    private void UpdateStatus()
    {
        var chosen = _items.Where(i => _selected.Contains((i.Kind, i.Id))).ToList();
        _delete.IsEnabled = !_busy && chosen.Count > 0;
        _clear.IsEnabled = !_busy;
        if (!_busy) _status.Text = chosen.Count == 0 ? "" : $"{chosen.Count} sélectionné(s), {Size(chosen.Sum(i => i.Bytes))}";
    }

    private void SetBusy(bool busy, string? text = null)
    {
        _busy = busy;
        if (text is not null) _status.Text = text;
        _kind.IsEnabled = _selectAll.IsEnabled = !busy;
        UpdateStatus();
        UpdateDestroy();
    }

    // ---- removing

    private async Task DeleteSelectedAsync()
    {
        var chosen = _items.Where(i => _selected.Contains((i.Kind, i.Id))).ToList();
        if (chosen.Count == 0) return;
        var answer = MessageBox.Show(this,
            $"Supprimer définitivement {chosen.Count} élément(s) ({Size(chosen.Sum(i => i.Bytes))}) ?\n\n" +
            "Ils disparaissent de cet ordinateur, du serveur et de l'autre appareil. Cette action est irréversible.",
            "Supprimer", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        SetBusy(true, "Suppression…");
        int removed;
        try { removed = await Task.Run(() => SlotSpace.DeleteItems(chosen)); }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException)
        {
            SetBusy(false, "Échec : rien n'a été supprimé.");
            return;
        }
        chosen.ForEach(i => _selected.Remove((i.Kind, i.Id)));
        Sync.SyncService.Instance.NotifyLocalChange();
        // At once: the hub's copies and the rows of the other device follow now rather than at the next pace.
        _status.Text = $"{removed} supprimé(s). Envoi au serveur…";
        await Sync.SyncService.Instance.RunAsync();
        SetBusy(false, SlotObjects.Offline ? $"{removed} supprimé(s) ici ; le serveur suivra dès qu'il sera joignable." : $"{removed} supprimé(s).");
        await ReloadAsync();
    }

    private async Task ClearCacheAsync()
    {
        SetBusy(true, "…");
        var (files, bytes) = await Task.Run(SlotSpace.ClearCache);
        SetBusy(false, files == 0 ? "Cache vidé." : $"Cache vidé ; {files} copie(s) locale(s) déjà sur le serveur supprimée(s) ({Size(bytes)}).");
        await ReloadAsync();
    }

    // ---- destroying

    private void UpdateDestroy() =>
        _destroy.IsEnabled = !_busy && _understood.IsChecked == true && _again.Password.Length > 0;

    private async Task DestroyAsync()
    {
        if (AppPaths.Slot is not { } slot) return;
        var text = _again.Password;
        _again.Clear();
        SetBusy(true, "Vérification…");
        var typed = await Task.Run(() => ProfileSlotKey.Derive(text));
        if (!CryptographicOperations.FixedTimeEquals(typed.Master, slot.Master))
        {
            SetBusy(false, "Ce n'est pas la phrase de ce profil : rien n'a été effacé.");
            return;
        }
        var sync = Sync.SyncService.Instance;
        if (sync.SlotHub is null && !sync.SlotHubGone)
        {
            SetBusy(false, "Aucun serveur relié : rien n'a été effacé.");
            return;
        }
        SetBusy(true, "Effacement…");
        await sync.HaltAsync();
        try
        {
            // The compute box's objects this profile's records point to (style copies, requests and results) go first.
            var settings = sync.Settings;
            using var box = sync.SlotHub is null || !settings.IsPaired ? null
                : new CacheClient(settings.HubUrl, settings.Token, ComputeBox.Keys, settings.DeviceName.Length > 0 ? settings.DeviceName : Environment.MachineName);
            await SlotSpace.DestroyAsync(sync.SlotHub, box); // false when a file was still open: taken on the way out (below)
        }
        catch (HubException ex)
        {
            // Nothing was touched: the slot goes on as before, its passes too.
            sync.Resume();
            SetBusy(false, ex.Status is null
                ? "Serveur injoignable : rien n'a été effacé. Réessaie quand il le sera."
                : $"Le serveur a refusé ({(int)ex.Status}) : rien n'a été effacé.");
            _destroy.IsEnabled = false;
            _understood.IsChecked = false;
            return;
        }
        // Once more as the process ends, whatever happened here: what could not go yet (a file still open), and what the
        // way out writes again (the window states saved to the settings file, a view saving what was typed).
        ProfileSlotSession.WipeOnExit = slot.SlotId;
        Destroyed = true;
        _busy = false;
        Close();
    }
}
