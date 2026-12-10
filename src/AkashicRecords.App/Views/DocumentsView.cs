using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Sync;
using AkashicRecords.Sync;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

/// <summary>
/// Archives › Documents: official papers (identity, health, housing…), sealed on disk and on the hub, opened with
/// Windows Hello (or the documents' phrase). Locked while the tab is not shown, after 5 minutes without input and when
/// Windows is locked (DocumentsView.IdleLock.cs). Pictures and PDF pages zoom.
/// </summary>
public sealed partial class DocumentsView : UserControl
{
    private readonly Grid _root = new();
    private readonly StackPanel _list = new();
    private readonly Grid _viewer = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _search = new() { Width = 200, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ComboBox _category = new() { Width = 170, Margin = new Thickness(8, 0, 0, 0) };
    /// <summary>Headless capture only (ArchivesView.ShowDocumentsForScreenshot): opens on the first document.</summary>
    internal static bool SelectFirstForScreenshot;
    private PaperDoc? _selected;
    private int _viewGeneration;

    public DocumentsView()
    {
        Content = _root;
        _search.Style = StyleOf("DarkTextBoxStyle");
        _search.ToolTip = "Chercher un document";
        _search.TextChanged += (_, _) => RefreshList();
        _category.Items.Add(new ComboBoxItem { Content = "Toutes les catégories", Tag = "" });
        foreach (var c in PapersStore.Categories) _category.Items.Add(new ComboBoxItem { Content = c, Tag = c });
        _category.SelectedIndex = 0;
        _category.Style = StyleOf("DarkComboBoxStyle");
        _category.SelectionChanged += (_, _) => RefreshList();
        _status.Foreground = Brush("TextMutedBrush");
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true) await ShowAsync();
            else { PapersSession.Lock(); _selected = null; }
        };
        Unloaded += (_, _) => PapersSession.Lock();
        // Files dragged in from the Explorer while the papers are open: added as with « Ajouter… ».
        _root.Background = Brushes.Transparent;
        _root.AllowDrop = true;
        _root.DragOver += (_, e) =>
        {
            e.Effects = PapersSession.Store is not null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        _root.Drop += (_, e) =>
        {
            if (PapersSession.Store is null || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            e.Handled = true;
            // After the drop has returned: the form is modal, and the Explorer waits (frozen) until Drop is done.
            // A folder brings its PDFs and pictures (subfolders too); when nothing comes, the line says why.
            var (dropped, why) = PapersStore.Dropped(files);
            if (why is not null) { _status.Text = why; return; }
            Dispatcher.InvokeAsync(() => AddFilesAsync(dropped));
        };
        StartIdleLock();
    }

    private bool _showing;

    private async Task ShowAsync()
    {
        if (_showing) return;
        _showing = true;
        try { await ShowCoreAsync(); }
        finally { _showing = false; }
    }

    // The shared parts (list, viewer, tabs) go into a freshly built screen: they leave the previous one first.
    private static void Detach(FrameworkElement element)
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case ContentControl control: control.Content = null; break;
            case Decorator decorator: decorator.Child = null; break;
        }
    }

    private async Task ShowCoreAsync()
    {
        if (PapersSession.Store is null) await ShowLockedAsync();
        else await ShowOpenAsync();
    }

    // ------------------------------------------------------------------ locked

    private async Task ShowLockedAsync()
    {
        _root.Children.Clear();
        var hello = PapersSession.HasDeviceKey && await PapersSession.HelloAvailableAsync();
        var first = !PapersSession.HasDeviceKey;
        var panel = new StackPanel { MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = "🔒 Documents", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush"), Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(Muted(first
            ? "Papiers officiels (identité, santé, logement…), gardés chiffrés sur cet ordinateur et sur le serveur, jamais dans les sauvegardes ni l'export. " +
              "Choisis une phrase : elle n'est demandée qu'une fois par appareil (la même sur le téléphone), ensuite Windows Hello suffit. " +
              "Sans la phrase et sans appareil ouvert, les documents sont perdus : garde-la en lieu sûr."
            : hello ? "Ouvre avec Windows Hello (visage, empreinte ou code PIN)." : "Windows Hello n'est pas disponible sur cet ordinateur : tape la phrase des documents."));
        if (_lockedWhy is { } why) { panel.Children.Add(Muted(why, 12, new Thickness(0, 6, 0, 0))); _lockedWhy = null; }
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

        if (hello)
        {
            var open = Pill("Déverrouiller", "PrimaryPillButtonStyle", async () =>
            {
                error.Text = "";
                var why = await PapersSession.UnlockWithHelloAsync(Window.GetWindow(this)!);
                if (why is not null) error.Text = why;
                else if (PapersSession.Store is not null) await ShowOpenAsync();
            });
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(open);
        }

        var phrase = new PasswordBox { Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(8, 6, 8, 6), Background = Brush("Surface2Brush"), Foreground = Brush("TextBrush") };
        var again = new PasswordBox { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(8, 6, 8, 6), Background = Brush("Surface2Brush"), Foreground = Brush("TextBrush") };
        var phrasePart = new StackPanel { Visibility = hello ? Visibility.Collapsed : Visibility.Visible };
        phrasePart.Children.Add(phrase);
        if (first)
        {
            phrasePart.Children.Add(Muted("La même phrase, encore une fois :", 11.5, new Thickness(0, 8, 0, 0)));
            phrasePart.Children.Add(again);
        }
        Button? go = null;
        go = Pill(first ? "Choisir cette phrase" : "Ouvrir", "PrimaryPillButtonStyle", async () =>
        {
            error.Text = "";
            if (phrase.Password.Length < 8) { error.Text = "Au moins 8 caractères (une phrase de quelques mots, c'est mieux)."; return; }
            if (first && phrase.Password != again.Password) { error.Text = "Les deux phrases ne sont pas pareilles."; return; }
            go!.IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var onHub = first ? await PapersSession.PhraseOnHubAsync(phrase.Password) : HubPresence.Exists;
                if (PapersHubText.Problem(onHub) is { } cannotTell) { error.Text = cannotTell; return; }
                if (onHub == HubPresence.Absent)
                {
                    Mouse.OverrideCursor = null;
                    var answer = MessageBox.Show(Window.GetWindow(this),
                        "Aucun document n'existe encore pour cette phrase sur le serveur.\n\nCréer un nouvel espace de documents avec elle ? " +
                        "Si tu en as déjà un sur ton téléphone, vérifie plutôt que c'est bien la même phrase.", "Documents", MessageBoxButton.YesNo);
                    if (answer != MessageBoxResult.Yes) return;
                    Mouse.OverrideCursor = Cursors.Wait;
                }
                var why = await PapersSession.UnlockWithPhraseAsync(phrase.Password);
                if (why is not null) { error.Text = why; return; }
                await ShowOpenAsync();
            }
            finally
            {
                Mouse.OverrideCursor = null;
                go.IsEnabled = true;
            }
        });
        go.HorizontalAlignment = HorizontalAlignment.Left;
        go.Margin = new Thickness(0, 12, 0, 0);
        phrasePart.Children.Add(go);
        panel.Children.Add(phrasePart);
        if (hello)
        {
            var usePhrase = Pill("Avec la phrase", "SecondaryPillButtonStyle", () => phrasePart.Visibility = Visibility.Visible);
            usePhrase.HorizontalAlignment = HorizontalAlignment.Left;
            usePhrase.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(usePhrase);
        }
        panel.Children.Add(error);
        _root.Children.Add(panel);
    }

    // ------------------------------------------------------------------ open

    private async Task ShowOpenAsync()
    {
        _root.Children.Clear();
        Detach(_list);
        Detach(_viewer);
        Detach(_tabs);
        Detach(_search);
        Detach(_category);
        Detach(_status);
        // Nouveau: the folder tabs choose the category; the box stays the state they set.
        _category.Visibility = IsNew ? Visibility.Collapsed : Visibility.Visible;
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = true };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Pill("＋ Ajouter…", "PrimaryPillButtonStyle", async () => await AddAsync()));
        left.Children.Add(_search);
        left.Children.Add(_category);
        DockPanel.SetDock(left, Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(Pill("Verrouiller", "SecondaryPillButtonStyle", async () => { PapersSession.Lock(); _selected = null; await ShowLockedAsync(); }));
        var forget = Pill("Oublier ici…", "SecondaryPillButtonStyle", async () =>
        {
            if (MessageBox.Show(Window.GetWindow(this),
                    "Retirer les documents de cet ordinateur ?\n\nLa phrase gardée ici et les copies chiffrées de cet ordinateur sont effacées. " +
                    "Le serveur et le téléphone gardent les leurs : la phrase les rouvrira.", "Documents", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            PapersSession.Forget();
            _selected = null;
            await ShowLockedAsync();
        });
        forget.Margin = new Thickness(8, 0, 0, 0);
        right.Children.Add(forget);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(left);
        bar.Children.Add(right);
        bar.Children.Add(_status);

        var page = new DockPanel { Margin = new Thickness(0) };
        DockPanel.SetDock(bar, Dock.Top);
        page.Children.Add(bar);
        if (IsNew) page.Children.Add(FolderBody());
        else
        {
            var listBorder = new Border
            {
                Child = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) },
                Background = Brush("Surface1Brush"), BorderBrush = Brush("BorderStrongBrush"), BorderThickness = new Thickness(1), Width = 320,
            };
            var body = new DockPanel();
            DockPanel.SetDock(listBorder, Dock.Left);
            body.Children.Add(listBorder);
            _viewer.Margin = new Thickness(14, 0, 0, 0);
            body.Children.Add(_viewer);
            page.Children.Add(body);
        }
        _root.Children.Add(page);

        if (SelectFirstForScreenshot) _selected = PapersSession.Store!.Docs.FirstOrDefault(d => d.IsPdf) ?? PapersSession.Store!.Docs.FirstOrDefault();
        var store = PapersSession.Store;
        RefreshList();
        await ShowDocAsync();
        // Locked meanwhile (the tab was left, « Verrouiller »): nothing more to sync or show.
        if (store is null || PapersSession.Store != store) return;
        _status.Text = "Synchronisation…";
        var why = await store.SyncAsync();
        if (PapersSession.Store != store) return;
        _status.Text = why ?? "";
        RefreshList();
        if (_selected is null) await ShowDocAsync();
    }

    private void RefreshList()
    {
        _list.Children.Clear();
        if (PapersSession.Store is not { } store) return;
        var query = _search.Text.Trim();
        var category = (_category.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var docs = store.Docs.Where(d => (category.Length == 0 || d.Category == category) &&
            (query.Length == 0 || d.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || d.Note.Contains(query, StringComparison.OrdinalIgnoreCase)
             || d.Category.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        if (IsNew) RenderFolderTabs(store, category);
        if (docs.Count == 0)
        {
            _list.Children.Add(Muted(store.Docs.Count == 0 ? "Aucun document. « ＋ Ajouter… » pour en mettre un (PDF ou image)." : "Rien ne correspond."));
            AddBinSection(store);
            return;
        }
        if (IsNew)
        {
            if (SoonestExpiry(docs) is { } alert) _list.Children.Add(alert);
            foreach (var d in docs) _list.Children.Add(FolderRow(d));
            AddBinSection(store);
            return;
        }
        // Classique: one neutral line on what comes due (the phone shows the same).
        if (ExpirySummary(store.Docs) is { } due) _list.Children.Add(Muted(due, 12.5, new Thickness(2, 0, 0, 10)));
        string? group = null;
        foreach (var d in docs)
        {
            if (d.Category != group)
            {
                group = d.Category;
                _list.Children.Add(new TextBlock
                {
                    Text = (group.Length == 0 ? "Autre" : group).ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold,
                    Foreground = Brush("TextFaintBrush"), Margin = new Thickness(2, 10, 0, 4),
                }.SmallText());
            }
            _list.Children.Add(Row(d));
        }
        AddBinSection(store);
    }

    // The question before a document goes to the documents' bin (still sealed, 30 days).
    private bool AskToBin(PaperDoc d) =>
        MessageBox.Show(Window.GetWindow(this), $"Supprimer « {d.Title} » ?\n\n{PapersStore.BinLine}", "Supprimer",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool _binOpen;

    // « Corbeille des documents » under the list (both looks), folded by default and shown only when it holds something:
    // the papers deleted in the last 30 days, still sealed, with « Restaurer » and « Supprimer définitivement ». Their
    // titles only ever show here, inside the unlocked vault (the Corbeille Akashic never lists them).
    private void AddBinSection(PapersStore store)
    {
        var binned = store.Binned;
        if (binned.Count == 0) return;
        var head = new TextBlock
        {
            Text = (_binOpen ? "▾ " : "▸ ") + $"Corbeille des documents · {binned.Count}", FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextMutedBrush"), Margin = new Thickness(2, 16, 0, 4), Cursor = Cursors.Hand,
        };
        head.MouseLeftButtonUp += (_, _) => { _binOpen = !_binOpen; RefreshList(); };
        _list.Children.Add(head);
        if (!_binOpen) return;
        foreach (var d in binned)
        {
            var stack = new StackPanel { Margin = new Thickness(10, 4, 10, 6) };
            stack.Children.Add(new TextBlock { Text = d.Title, Foreground = Brush("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            var left = PapersStore.DaysLeft(d, DateTime.UtcNow);
            stack.Children.Add(Muted(left switch { 0 => "Part pour de bon à la prochaine synchro", 1 => "Encore 1 jour dans la corbeille", _ => $"Encore {left} jours dans la corbeille" }, 11.5));
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            actions.Children.Add(Pill("Restaurer", "SecondaryPillButtonStyle", async () =>
            {
                await store.RestoreAsync(d.Id);
                RefreshList();
                _status.Text = await store.SyncAsync() ?? "";
            }));
            var purge = Pill("Supprimer définitivement", "SecondaryPillButtonStyle", async () =>
            {
                if (!ConfirmDelete.Ask($"Supprimer définitivement « {d.Title} » sur tous les appareils ?")) return;
                await store.PurgeAsync(d.Id);
                RefreshList();
                _status.Text = await store.SyncAsync() ?? "";
            });
            purge.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(purge);
            stack.Children.Add(actions);
            _list.Children.Add(stack);
        }
    }

    private Border Row(PaperDoc d)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = d.Title, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        var (expiry, color) = Expiry(d);
        var line = (d.IsPdf ? "PDF" : "Image") + (expiry.Length > 0 ? " · " + expiry : "");
        stack.Children.Add(new TextBlock { Text = line, FontSize = 11.5, Foreground = color ?? Brush("TextMutedBrush") }.SmallText());
        var row = new Border
        {
            Child = stack, Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 3), Cursor = Cursors.Hand,
            Background = _selected?.Id == d.Id ? Brush("AccentSoftBrush") : Brushes.Transparent,
        };
        row.MouseLeftButtonUp += async (_, _) => { _selected = d; RefreshList(); await ShowDocAsync(); };
        return row;
    }

    /// <summary>« 2 documents arrivent à échéance dans les 3 mois · 1 document a expiré », or null when none.</summary>
    private static string? ExpirySummary(IEnumerable<PaperDoc> docs)
    {
        var days = docs.Select(d => DateTime.TryParse(d.Expires, out var date) ? (date.Date - DateTime.Today).TotalDays : (double?)null).OfType<double>().ToList();
        var soon = days.Count(d => d is >= 0 and <= 90);
        var past = days.Count(d => d < 0);
        var parts = new List<string>();
        if (soon > 0) parts.Add(soon == 1 ? "1 document arrive à échéance dans les 3 mois" : $"{soon} documents arrivent à échéance dans les 3 mois");
        if (past > 0) parts.Add(past == 1 ? "1 document a expiré" : $"{past} documents ont expiré");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>"expire le 2 mai 2031" (red once expired, orange within 3 months), or "" without a date.</summary>
    private (string Text, Brush? Color) Expiry(PaperDoc d)
    {
        if (!DateTime.TryParse(d.Expires, out var date)) return ("", null);
        var days = (date.Date - DateTime.Today).TotalDays;
        var text = (days < 0 ? "expiré le " : "expire le ") + date.ToString("d MMMM yyyy");
        if (IsNew) return (text, days < 0 ? Brush("Rd.Doc.Expired") : days <= 90 ? Brush("Rd.Doc.Soon") : null);
        return (text, days < 0 ? Brushes.IndianRed : days <= 90 ? Brushes.Orange : null);
    }

    private async Task ShowDocAsync()
    {
        var generation = ++_viewGeneration;
        _viewer.Children.Clear();
        if (PapersSession.Store is not { } store || _selected is not { } d || store.Docs.All(x => x.Id != d.Id))
        {
            _selected = null;
            _viewer.Children.Add(new TextBlock
            {
                Text = "Choisis un document.", Foreground = Brush("TextMutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            return;
        }
        d = store.Docs.First(x => x.Id == d.Id);
        if (IsNew) { await ShowDocPanelAsync(store, d, generation); return; }
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = d.Title, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush"), TextWrapping = TextWrapping.Wrap });
        var (expiry, color) = Expiry(d);
        var sub = d.Category + (expiry.Length > 0 ? " · " + expiry : "");
        head.Children.Add(new TextBlock { Text = sub, Foreground = color ?? Brush("TextMutedBrush") });
        if (d.Note.Length > 0) head.Children.Add(new TextBlock { Text = d.Note, Foreground = Brush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(Pill("Modifier…", "SecondaryPillButtonStyle", async () =>
        {
            if (EditDialog(d.Title, d.Category, d.Expires, d.Note) is not { } e) return;
            await store.UpdateAsync(d with { Title = e.Title, Category = e.Category, Expires = e.Expires, Note = e.Note });
            RefreshList();
            await ShowDocAsync();
            _status.Text = await store.SyncAsync() ?? "";
        }));
        var save = Pill("Enregistrer une copie…", "SecondaryPillButtonStyle", async () =>
        {
            var dialog = new SaveFileDialog { FileName = Safe(d.Title) + d.Ext, Filter = "Document|*" + d.Ext };
            ProfileDialogs.Quiet(dialog);
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            if (await store.ReadAsync(d) is { } bytes) await File.WriteAllBytesAsync(dialog.FileName, bytes);
            else _status.Text = "Ce document n'est ni ici ni joignable sur le serveur.";
        });
        save.Margin = new Thickness(8, 0, 0, 0);
        save.ToolTip = "Une copie lisible, là où tu le choisis (par exemple pour l'envoyer). Elle n'est plus chiffrée.";
        actions.Children.Add(save);
        var delete = Pill("Supprimer…", "SecondaryPillButtonStyle", async () =>
        {
            if (!AskToBin(d)) return;
            await store.DeleteAsync(d.Id);
            _selected = null;
            RefreshList();
            await ShowDocAsync();
            _status.Text = await store.SyncAsync() ?? "";
        });
        delete.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(delete);
        head.Children.Add(actions);

        var dock = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        var loading = Muted("Ouverture…");
        dock.Children.Add(loading);
        _viewer.Children.Add(dock);

        var bytes = await store.ReadAsync(d);
        if (generation != _viewGeneration) return;
        dock.Children.Remove(loading);
        if (bytes is null) { dock.Children.Add(Muted("Ce document n'est ni sur cet ordinateur ni joignable sur le serveur pour l'instant.")); return; }
        dock.Children.Add(d.IsPdf ? await PdfPagesAsync(bytes) : ImageView(bytes));
    }

    private FrameworkElement ImageView(byte[] bytes)
    {
        using var bitmap = ImageEditing.DecodeOriented(bytes);
        if (bitmap is null) return Muted("Cette image ne s'ouvre pas sur cet ordinateur.");
        return new ZoomableImage { Source = ImageEditing.ToBitmapSource(bitmap) };
    }

    /// <summary>Every page of a PDF (Windows' own renderer), one under the other; Ctrl+wheel zooms, a drag scrolls.</summary>
    private async Task<FrameworkElement> PdfPagesAsync(byte[] bytes)
    {
        var pages = new StackPanel();
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(stream);
            for (uint i = 0; i < pdf.PageCount; i++)
            {
                using var page = pdf.GetPage(i);
                using var png = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(png, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 1600 });
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = png.AsStreamForRead();
                image.EndInit();
                image.Freeze();
                pages.Children.Add(new Border
                {
                    Child = new Image { Source = image, Stretch = Stretch.Uniform }, Background = Brushes.White, Margin = new Thickness(0, 0, 0, 12),
                });
            }
        }
        catch (Exception)
        {
            return Muted("Ce PDF ne s'ouvre pas ici. « Enregistrer une copie… » le donne à un autre lecteur.");
        }
        var scale = new ScaleTransform(1, 1);
        pages.LayoutTransform = scale;
        var scroller = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        // At zoom 1 the pages take the panel's width; zooming scales them past it (then the scroll bars move around).
        scroller.SizeChanged += (_, _) => pages.Width = Math.Max(200, scroller.ActualWidth - 24);
        scroller.PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            var z = Math.Clamp(scale.ScaleX * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.5, 5);
            scale.ScaleX = scale.ScaleY = z;
            e.Handled = true;
        };
        var hint = Muted("Ctrl + molette pour zoomer.", 11);
        var dock = new DockPanel();
        DockPanel.SetDock(hint, Dock.Bottom);
        dock.Children.Add(hint);
        dock.Children.Add(scroller);
        return dock;
    }

    private async Task AddAsync()
    {
        if (PapersSession.Store is null) return;
        var pick = new OpenFileDialog { Filter = "PDF ou image|*.pdf;*.jpg;*.jpeg;*.png;*.webp;*.heic;*.bmp;*.tif;*.tiff|Tous|*.*", Title = "Ajouter des documents", Multiselect = true };
        ProfileDialogs.Quiet(pick);
        if (pick.ShowDialog(Window.GetWindow(this)) != true) return;
        await AddFilesAsync(pick.FileNames);
    }

    // Each file gets its own title, category and date (the dialog, its name filled in; closing it skips that file).
    private async Task AddFilesAsync(IReadOnlyList<string> files)
    {
        if (PapersSession.Store is not { } store || files.Count == 0) return;
        PaperDoc? last = null;
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var name = Path.GetFileNameWithoutExtension(file);
            if (EditDialog(name, "", null, "", files.Count > 1 ? $"Document {i + 1} sur {files.Count}" : null) is not { } e) continue;
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = $"« {name} » n'a pas pu être lu."; continue; }
            last = await store.AddAsync(bytes, e.Title, e.Category, Path.GetExtension(file), e.Expires, e.Note);
            if (PapersSession.Store != store) return; // locked meanwhile
        }
        if (last is null) return;
        _selected = last;
        RefreshList();
        await ShowDocAsync();
        _status.Text = "Envoi…";
        _status.Text = await store.SyncAsync() ?? "";
    }

    private sealed record Edited(string Title, string Category, string? Expires, string Note);

    private Edited? EditDialog(string title, string category, string? expires, string note, string? heading = null)
    {
        var window = new Window
        {
            Title = heading ?? "Document", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Background = AppBrush("AppBgBrush"),
        };
        var titleBox = new TextBox { Text = title, Style = Application.Current.TryFindResource("DarkTextBoxStyle") as Style };
        var categoryBox = new ComboBox { Style = Application.Current.TryFindResource("DarkComboBoxStyle") as Style };
        foreach (var c in PapersStore.Categories) categoryBox.Items.Add(c);
        categoryBox.SelectedItem = PapersStore.Categories.Contains(category) ? category : PapersStore.Categories[^1];
        var date = new DatePicker { SelectedDate = DateTime.TryParse(expires, out var dt) ? dt : null };
        var noteBox = new TextBox { Text = note, Height = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Style = Application.Current.TryFindResource("DarkTextBoxStyle") as Style };
        var stack = new StackPanel { Margin = new Thickness(18) };
        stack.Children.Add(Label("Titre"));
        stack.Children.Add(titleBox);
        stack.Children.Add(Label("Catégorie"));
        stack.Children.Add(categoryBox);
        stack.Children.Add(Label("Date d'expiration (facultatif)"));
        stack.Children.Add(date);
        stack.Children.Add(Label("Note (facultatif)"));
        stack.Children.Add(noteBox);
        var ok = Pill("Enregistrer", "PrimaryPillButtonStyle", () => window.DialogResult = true);
        ok.Style = Application.Current.TryFindResource("PrimaryPillButtonStyle") as Style;
        ok.IsDefault = true;
        ok.Margin = new Thickness(0, 14, 0, 0);
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        stack.Children.Add(ok);
        window.Content = stack;
        titleBox.Loaded += (_, _) => { titleBox.Focus(); titleBox.SelectAll(); };
        if (window.ShowDialog() != true) return null;
        var t = titleBox.Text.Trim();
        return new Edited(t.Length == 0 ? "Document" : t, categoryBox.SelectedItem as string ?? "Autre", date.SelectedDate?.ToString("yyyy-MM-dd"), noteBox.Text.Trim());
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    // The add / edit dialog is its own window: it cannot see the section's tokens (Nouveau), so it keeps the app's look.
    private static Brush AppBrush(string key) => Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    private TextBlock Label(string text) => new TextBlock
    {
        Text = text, Foreground = AppBrush("TextMutedBrush"), FontSize = 11.5, Margin = new Thickness(0, 10, 0, 4),
    }.SmallText();

    private TextBlock Muted(string text, double size = 13, Thickness? margin = null) => new()
    {
        Text = text, Foreground = Brush("TextMutedBrush"), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0),
    };

    private Button Pill(string text, string style, Action onClick)
    {
        var b = new Button { Content = text, Style = StyleOf(style), Cursor = Cursors.Hand };
        b.Click += (_, _) => onClick();
        return b;
    }

    private Button Pill(string text, string style, Func<Task> onClick)
    {
        var b = new Button { Content = text, Style = StyleOf(style), Cursor = Cursors.Hand };
        b.Click += async (_, _) =>
        {
            try { await onClick(); }
            catch (Exception ex) { MessageBox.Show(Window.GetWindow(b), "Ça n'a pas marché : " + ex.Message, "Documents"); }
        };
        return b;
    }

    // Through the tree: inside Archives in the Nouveau style the keys resolve to the Documents tokens; otherwise to the
    // app's brushes, as before.
    private Brush Brush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    private Style? StyleOf(string key) => TryFindResource(key) as Style;

    /// <summary>True inside a redesigned screen (« Style de l'app » = Nouveau).</summary>
    private bool IsNew => TryFindResource("Rd.Page") is not null;

    /// <summary>« Style de l'app » or « Thème » changed: the open screen is rebuilt in the new colours.</summary>
    public async void Restyle()
    {
        _search.Style = StyleOf("DarkTextBoxStyle");
        _category.Style = StyleOf("DarkComboBoxStyle");
        _status.Foreground = Brush("TextMutedBrush");
        if (IsVisible) await ShowAsync();
    }
}
