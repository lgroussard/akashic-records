using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// Outils → « Corbeille Akashic »: the items deleted in Akashic (journal entries, notes, recipes, poems, photos, events…),
// kept 30 days before they go for good (AkashicBin). The same bin on every device: what is deleted on the phone is here,
// what is restored here comes back on the phone. In a profile slot, the slot's own bin.
// A list by day of deletion, filtered by kind; several chosen with Ctrl or Maj. « Restaurer » puts them back where they
// were, with what goes with them; « Supprimer définitivement » and « Vider la corbeille » remove for good after a question.
// Not to be confused with « Corbeille de Windows » (RecycleBinWindow: the PC's files).
public sealed class AkashicBinWindow : Window
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private readonly AkashicBin _bin = new(new SqliteConnectionFactory());
    private List<BinEntry> _all = new();
    private string? _kind; // null = Tout

    private readonly ListBox _list = new();
    private readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FontSize = 12 };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _empty = new()
    {
        Text = "La corbeille est vide.", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly Button _restore, _delete, _emptyAll;

    public AkashicBinWindow()
    {
        Title = "Corbeille Akashic";
        Width = Math.Min(900, SystemParameters.WorkArea.Width * 0.7);
        Height = SystemParameters.WorkArea.Height * 0.8;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // « Nouveau »: the warm paper tokens of Notes (light or dark), opaque; « Classique »: the app's own brushes.
        var config = new ConfigService().Load();
        if (Themes.RedesignTheme.IsNew(config))
        {
            var theme = Themes.RedesignTheme.Create(Themes.RedesignTheme.Section.Notes, Themes.RedesignTheme.IsDark(config));
            Resources.MergedDictionaries.Add(theme);
            if (theme.Contains("Rd.Font.Sans")) SetResourceReference(FontFamilyProperty, "Rd.Font.Sans");
            Background = Opaque(theme["Rd.Page"] as Brush) ?? Res("AppBgBrush");
        }
        else Background = Res("AppBgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        _count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new DockPanel { Margin = new Thickness(18, 16, 18, 4) };
        var refresh = BarButton("↻ Relire", Reload);
        DockPanel.SetDock(refresh, Dock.Right);
        top.Children.Add(refresh);
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = "CORBEILLE AKASHIC", FontWeight = FontWeights.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(_count);
        top.Children.Add(heading);
        page.Children.Add(top);

        var hint = new TextBlock
        {
            Text = AppPaths.InSlot
                ? "Ce que tu supprimes dans ce profil attend ici 30 jours, puis part pour de bon. Cette corbeille est celle du profil."
                : "Ce que tu supprimes dans Akashic attend ici 30 jours, puis part pour de bon. C'est la même corbeille sur le PC et le téléphone : " +
                  "restaurer ici restaure partout.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 2, 18, 8),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetRow(hint, 1);
        page.Children.Add(hint);

        _chips.Margin = new Thickness(16, 0, 16, 6);
        Grid.SetRow(_chips, 2);
        page.Children.Add(_chips);

        _list.SelectionMode = SelectionMode.Extended;
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Margin = new Thickness(10, 0, 10, 0);
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list.SetResourceReference(ForegroundProperty, "TextBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemContainerStyle = RowStyle();
        _list.SelectionChanged += (_, _) => UpdateActions();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && Chosen().Count > 0) { DeleteForGood(Chosen()); e.Handled = true; }
        };
        Grid.SetRow(_list, 3);
        page.Children.Add(_list);
        Grid.SetRow(_empty, 3);
        page.Children.Add(_empty);

        var bar = new DockPanel { Margin = new Thickness(18, 10, 18, 16) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _restore = BarButton("Restaurer", () => Restore(Chosen()), primary: true);
        _delete = BarButton("Supprimer définitivement", () => DeleteForGood(Chosen()));
        _emptyAll = BarButton("Vider la corbeille", EmptyAll);
        foreach (var b in new[] { _restore, _delete, _emptyAll }) { b.Margin = new Thickness(8, 0, 0, 0); actions.Children.Add(b); }
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        bar.Children.Add(_status);
        Grid.SetRow(bar, 4);
        page.Children.Add(bar);

        // The page carries the window's paper too (a capture of Content alone then shows it as on screen).
        page.SetBinding(Panel.BackgroundProperty, new System.Windows.Data.Binding(nameof(Background)) { Source = this });
        Content = page;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Loaded += (_, _) => Reload();
    }

    /// <summary>Opens the window (also in a profile slot: the slot's own bin).</summary>
    public static void Open(Window? owner) => new AkashicBinWindow { Owner = owner }.Show();

    // ------------------------------------------------------------------ the list

    private void Reload()
    {
        try
        {
            // Paired: only once a sync of this run has succeeded (a restore made elsewhere has arrived), as at startup.
            var sync = Sync.SyncService.Instance;
            if (AkashicBin.PurgeAllowed(sync.Settings.IsPaired, sync.LastSuccess, AkashicBin.SessionStart)) _bin.PurgeExpired();
            _all = _bin.List().ToList();
            _status.Text = "";
        }
        catch (Exception ex)
        {
            _all = new();
            _status.Text = "La corbeille n'a pas pu être lue : " + ex.Message;
        }
        if (_kind is not null && _all.All(e => e.Kind != _kind)) _kind = null;
        ShowChips();
        ShowList();
    }

    private void ShowChips()
    {
        _chips.Children.Clear();
        void Chip(string label, string? kind, int n)
        {
            var chip = BarButton($"{label} · {n}", () => { _kind = kind; ShowChips(); ShowList(); }, primary: _kind == kind);
            chip.Padding = new Thickness(12, 4, 12, 4);
            chip.Margin = new Thickness(0, 0, 6, 6);
            _chips.Children.Add(chip);
        }
        if (_all.Count == 0) return;
        Chip("Tout", null, _all.Count);
        foreach (var g in _all.GroupBy(e => e.Kind).OrderBy(g => g.Key, StringComparer.Create(French, true)))
            Chip(g.Key, g.Key, g.Count());
    }

    private void ShowList()
    {
        _list.Items.Clear();
        var shown = _all.Where(e => _kind is null || e.Kind == _kind).ToList();
        string? day = null;
        foreach (var e in shown)
        {
            var d = DayLabel(e.DeletedAt);
            if (d != day)
            {
                day = d;
                var header = new TextBlock { Text = d, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 12, 0, 4) };
                header.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                _list.Items.Add(new ListBoxItem { Content = header, IsEnabled = false, Focusable = false });
            }
            _list.Items.Add(new ListBoxItem { Content = Row(e), Tag = e });
        }
        _count.Text = _all.Count == 0 ? "" : _all.Count == 1 ? "1 élément" : $"{_all.Count} éléments";
        _empty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
    }

    private static string DayLabel(DateTime at)
    {
        var today = DateTime.Today;
        if (at.Date == today) return "Supprimé aujourd'hui";
        if (at.Date == today.AddDays(-1)) return "Supprimé hier";
        return "Supprimé le " + at.ToString("d MMMM yyyy", French);
    }

    private static UIElement Row(BinEntry e)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tag = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        tag.SetResourceReference(Border.BackgroundProperty, "Surface3Brush");
        var tagText = new TextBlock { Text = e.Kind, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        tagText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        tag.Child = tagText;
        grid.Children.Add(tag);

        var text = new StackPanel { Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        // A photo or a reference image: its picture, not its file path (the title falls back to the path).
        var picture = e.Table is "Photo" or "RefImage" ? ImagePathOf(e) : null;
        var title = picture is not null && string.Equals(e.Title, picture, StringComparison.OrdinalIgnoreCase) ? "" : e.Title;
        // No title of its own: its file name (a video often has none), readable in a slot too.
        if (title.Trim().Length == 0 && picture is not null) title = MediaStorage.DisplayName(MediaStorage.ResolveFullPath(picture));
        text.Children.Add(new TextBlock { Text = title.Length > 0 ? title : "(sans titre)", FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = Detail(e);
        if (detail.Length > 0)
        {
            var line = new TextBlock { Text = detail, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            text.Children.Add(line);
        }
        if (picture is not null)
        {
            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var thumb = Thumbnail(picture);
            DockPanel.SetDock(thumb, Dock.Left);
            row.Children.Add(thumb);
            text.Margin = new Thickness(10, 0, 10, 0);
            row.Children.Add(text);
            Grid.SetColumn(row, 1);
            grid.Children.Add(row);
        }
        else
        {
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
        }

        var left = (e.GoesAt.Date - DateTime.Today).Days;
        var when = new TextBlock
        {
            Text = $"à {e.DeletedAt:HH:mm} · " + (left <= 0 ? "part aujourd'hui" : left == 1 ? "part demain" : $"part dans {left} jours"),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
        };
        when.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(when, 2);
        grid.Children.Add(when);
        return grid;
    }

    private static string? ImagePathOf(BinEntry e)
    {
        try
        {
            using var c = new SqliteConnectionFactory().CreateOpenConnection();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT ImagePath FROM \"{e.Table}\" WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", e.Id);
            return cmd.ExecuteScalar() as string;
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    // A 56 px square, filled in the background (upright, its poster for a video); a plain tile when it cannot be read.
    private static FrameworkElement Thumbnail(string relativePath)
    {
        var image = new Image { Stretch = Stretch.UniformToFill };
        var full = MediaStorage.ResolveFullPath(relativePath);
        var isVideo = VideoPosters.IsVideo(full);
        FrameworkElement content = image;
        if (isVideo)
        {
            // A video: its poster frame (VideoPosters) with the play mark, as in the Archives.
            var layers = new Grid();
            layers.Children.Add(image);
            layers.Children.Add(VideoPosters.Badge(24));
            content = layers;
        }
        var box = new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = content, Margin = new Thickness(10, 2, 0, 2) };
        box.SetResourceReference(Border.BackgroundProperty, "Surface3Brush");
        _ = Task.Run(() =>
        {
            try
            {
                // A video always has a picture: its poster, the hub's preview in a slot, or VideoPosters' plain frame.
                if (!isVideo && !AkashicRecords.Infrastructure.Storage.DataFiles.Exists(full)) return null;
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 112;
                MediaImage.SetSource(bitmap, full);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                return null;
            }
        }).ContinueWith(t => { if (t.Result is { } source) image.Source = source; }, TaskScheduler.FromCurrentSynchronizationContext());
        return box;
    }

    /// <summary>The short line under a title: a date written as dates are read, the rest as it is.</summary>
    private static string Detail(BinEntry e)
    {
        if (DateTime.TryParseExact(e.Detail, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d.ToString("d MMMM yyyy", French);
        return e.Detail;
    }

    private List<BinEntry> Chosen() => _list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag).OfType<BinEntry>().ToList();

    private void UpdateActions()
    {
        var n = Chosen().Count;
        _restore.IsEnabled = n > 0;
        _delete.IsEnabled = n > 0;
        _emptyAll.IsEnabled = _all.Count > 0;
    }

    // ------------------------------------------------------------------ actions

    private void Restore(List<BinEntry> items)
    {
        if (items.Count == 0) return;
        var refused = new List<string>();
        foreach (var e in items)
            if (_bin.Restore(e.Table, e.Id) is { } why) refused.Add($"« {e.Title} » : {why}");
        Reload();
        var done = items.Count - refused.Count;
        // The section open behind shows what came back at once, as after a sync.
        if (done > 0) Sync.SyncService.Instance.NotifyLocalChange();
        _status.Text = done == 0 ? "" : done == 1 ? "1 élément restauré : il est de retour à sa place." : $"{done} éléments restaurés : ils sont de retour à leur place.";
        if (refused.Count > 0)
            MessageBox.Show(this, string.Join("\n\n", refused), "Corbeille Akashic", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void DeleteForGood(List<BinEntry> items)
    {
        if (items.Count == 0) return;
        var what = items.Count == 1 ? $"« {items[0].Title} »" : $"ces {items.Count} éléments";
        if (MessageBox.Show(this, $"Supprimer définitivement {what} ?\n\nIls partent de tous les appareils, avec leurs fichiers. Ce ne pourra pas être annulé.",
                "Supprimer définitivement", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var e in items) _bin.Purge(e.Table, e.Id);
        Reload();
        _status.Text = items.Count == 1 ? "1 élément supprimé définitivement." : $"{items.Count} éléments supprimés définitivement.";
    }

    private void EmptyAll()
    {
        if (_all.Count == 0) return;
        if (MessageBox.Show(this, $"Vider la corbeille Akashic ({(_all.Count == 1 ? "1 élément" : $"{_all.Count} éléments")}) ?\n\n" +
                                  "Tout ce qu'elle contient part de tous les appareils, avec les fichiers. Ce ne pourra pas être annulé.",
                "Vider la corbeille", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var n = _bin.Empty();
        Reload();
        _status.Text = n == 1 ? "1 élément supprimé définitivement." : $"{n} éléments supprimés définitivement.";
    }

    // ------------------------------------------------------------------ helpers

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private static Brush? Opaque(Brush? brush)
    {
        if (brush is null) return null;
        var clone = brush.CloneCurrentValue();
        clone.Opacity = 1;
        clone.Freeze();
        return clone;
    }

    private static Button BarButton(string text, Action onClick, bool primary = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6), Cursor = Cursors.Hand, MinHeight = 30 };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Style RowStyle() => (Style)XamlReader.Parse(
        """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
            <Setter Property="Padding" Value="8,7"/>
            <Setter Property="Margin" Value="0,1"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ListBoxItem">
                        <Border x:Name="Bg" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Background="Transparent" CornerRadius="6" Padding="{TemplateBinding Padding}">
                            <ContentPresenter/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <MultiTrigger>
                                <MultiTrigger.Conditions>
                                    <Condition Property="IsMouseOver" Value="True"/>
                                    <Condition Property="IsEnabled" Value="True"/>
                                </MultiTrigger.Conditions>
                                <Setter TargetName="Bg" Property="Background" Value="{DynamicResource Surface2Brush}"/>
                            </MultiTrigger>
                            <Trigger Property="IsSelected" Value="True"><Setter TargetName="Bg" Property="Background" Value="{DynamicResource AccentSoftBrush}"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """);
}
