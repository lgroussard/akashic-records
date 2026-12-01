using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.App.Sync;
using AkashicRecords.Sync;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau (Themes\Redesign\Documents.*): the papers as a folder with tabs, one per category (TOUT
// first), the list of documents as cards on the left with what expires soon on top, the open one on the right in a
// panel with its actions in its header line. Same store, same lock, same zoomable pictures and PDF pages as Classique.
public sealed partial class DocumentsView
{
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };

    private FrameworkElement FolderBody()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(0, 10, 10, 10),
            Padding = new Thickness(24),
            Background = Brush("Rd.Surface"),
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var list = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        grid.Children.Add(list);
        _viewer.Margin = new Thickness(0);
        Grid.SetColumn(_viewer, 2);
        grid.Children.Add(_viewer);
        card.Child = grid;

        var folder = new DockPanel();
        DockPanel.SetDock(_tabs, Dock.Top);
        folder.Children.Add(_tabs);
        folder.Children.Add(card);
        return folder;
    }

    // TOUT, IDENTITÉ, SANTÉ…: the open one joins the card below it.
    private void RenderFolderTabs(PapersStore store, string category)
    {
        _tabs.Children.Clear();
        for (var i = 0; i < _category.Items.Count; i++)
        {
            if (_category.Items[i] is not ComboBoxItem item || item.Tag is not string tag) continue;
            if (tag.Length > 0 && store.Docs.All(d => d.Category != tag)) continue; // only the folders that hold papers
            var open = tag == category;
            var label = new TextBlock
            {
                Text = (tag.Length == 0 ? "Tout" : tag).ToUpperInvariant(),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = TryFindResource("Rd.Font.Mono") as FontFamily ?? new FontFamily("Consolas"),
                Foreground = Brush(open ? "Rd.Ink" : "Rd.InkMuted"),
            };
            var tab = new Border
            {
                Child = label,
                Padding = new Thickness(18, 10, 18, 10),
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(10, 10, 0, 0),
                Background = Brush(open ? "Rd.Surface" : "Rd.Tint"),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            var index = i;
            tab.MouseLeftButtonUp += (_, _) => _category.SelectedIndex = index; // RefreshList follows
            _tabs.Children.Add(tab);
        }
    }

    // The paper that expires first, when within three months (or already expired), said plainly above the list.
    private Border? SoonestExpiry(IEnumerable<PaperDoc> docs)
    {
        var soon = docs
            .Select(d => (Doc: d, Date: DateTime.TryParse(d.Expires, out var date) ? date.Date : (DateTime?)null))
            .Where(x => x.Date is { } date && (date - DateTime.Today).TotalDays <= 90)
            .OrderBy(x => x.Date).FirstOrDefault();
        if (soon.Doc is null) return null;
        var days = (int)(soon.Date!.Value - DateTime.Today).TotalDays;
        var text = days < 0 ? $"{soon.Doc.Title} : expiré depuis {-days} jour{(days < -1 ? "s" : "")}."
            : days == 0 ? $"{soon.Doc.Title} : expire aujourd'hui."
            : $"{soon.Doc.Title} : expire dans {days} jour{(days > 1 ? "s" : "")}.";
        return new Border
        {
            Child = new TextBlock { Text = text, FontSize = 13, Foreground = Brush("Rd.Doc.AlertInk"), TextWrapping = TextWrapping.Wrap },
            Background = Brush("Rd.Doc.AlertBg"),
            BorderBrush = Brush("Rd.Doc.AlertLine"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 10),
        };
    }

    // A document of the list: a small sheet with its kind, the title, its expiry in mono.
    private Border FolderRow(PaperDoc d)
    {
        var mono = TryFindResource("Rd.Font.Mono") as FontFamily ?? new FontFamily("Consolas");
        var sheet = new Border
        {
            Width = 44,
            Height = 56,
            CornerRadius = new CornerRadius(4),
            Background = Brush("Rd.PageAlt"),
            BorderBrush = Brush("Rd.FieldLine"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0, 0, 0, 4),
            Child = new TextBlock
            {
                Text = d.IsPdf ? "PDF" : "IMG", FontFamily = mono, FontSize = 12, Foreground = Brush("Rd.InkMuted"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            },
        };
        var (expiry, color) = Expiry(d);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = d.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brush("Rd.Ink"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = expiry.Length > 0 ? expiry : (d.Category.Length > 0 ? d.Category : "pas d'expiration"),
            FontFamily = mono, FontSize = 12, Foreground = color ?? Brush("Rd.InkMuted"), Margin = new Thickness(0, 2, 0, 0),
        });
        var row = new DockPanel();
        DockPanel.SetDock(sheet, Dock.Left);
        row.Children.Add(sheet);
        row.Children.Add(text);
        var selected = _selected?.Id == d.Id;
        var card = new Border
        {
            Child = row,
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10),
            CornerRadius = new CornerRadius(10),
            Background = Brush(selected ? "Rd.Selection" : "Rd.Surface"),
            BorderBrush = Brush(selected ? "Rd.AccentText" : "Rd.Line"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        card.MouseLeftButtonUp += async (_, _) => { _selected = d; RefreshList(); await ShowDocAsync(); };
        return card;
    }

    // The open document: a panel with its header line (title, kind, actions) over the picture or the pages.
    private async Task ShowDocPanelAsync(PapersStore store, PaperDoc d, int generation)
    {
        var (expiry, color) = Expiry(d);
        var title = new TextBlock { Text = d.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brush("Rd.Ink"), VerticalAlignment = VerticalAlignment.Center };
        var kind = new TextBlock
        {
            Text = (d.IsPdf ? "PDF" : "Image") + (d.Category.Length > 0 ? " · " + d.Category : "") + (expiry.Length > 0 ? " · " + expiry : ""),
            FontFamily = TryFindResource("Rd.Font.Mono") as FontFamily ?? new FontFamily("Consolas"),
            FontSize = 12, Foreground = color ?? Brush("Rd.InkMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Button Link(string text, Func<Task> onClick)
        {
            var b = Pill(text, "Doc.LinkButton", onClick);
            b.Margin = new Thickness(14, 0, 0, 0);
            return b;
        }
        actions.Children.Add(Link("Modifier…", async () =>
        {
            if (EditDialog(d.Title, d.Category, d.Expires, d.Note) is not { } e) return;
            await store.UpdateAsync(d with { Title = e.Title, Category = e.Category, Expires = e.Expires, Note = e.Note });
            RefreshList();
            await ShowDocAsync();
            _status.Text = await store.SyncAsync() ?? "";
        }));
        var save = Link("Enregistrer une copie", async () =>
        {
            var dialog = new SaveFileDialog { FileName = Safe(d.Title) + d.Ext, Filter = "Document|*" + d.Ext };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            if (await store.ReadAsync(d) is { } content) await File.WriteAllBytesAsync(dialog.FileName, content);
            else _status.Text = "Ce document n'est ni ici ni joignable sur le serveur.";
        });
        save.ToolTip = "Une copie lisible, là où tu le choisis (par exemple pour l'envoyer). Elle n'est plus chiffrée.";
        actions.Children.Add(save);
        actions.Children.Add(Link("Supprimer…", async () =>
        {
            if (MessageBox.Show(Window.GetWindow(this), $"Supprimer « {d.Title} » sur tous les appareils ?\n\nIl ne pourra pas être récupéré.", "Documents",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            await store.DeleteAsync(d.Id);
            _selected = null;
            RefreshList();
            await ShowDocAsync();
            _status.Text = await store.SyncAsync() ?? "";
        }));

        var header = new DockPanel { LastChildFill = false, Height = 50, Margin = new Thickness(16, 0, 16, 0) };
        DockPanel.SetDock(title, Dock.Left);
        DockPanel.SetDock(kind, Dock.Left);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(title);
        header.Children.Add(kind);
        header.Children.Add(actions);
        var headerLine = new Border { Child = header, BorderBrush = Brush("Rd.Line"), BorderThickness = new Thickness(0, 0, 0, 1) };

        var dock = new DockPanel();
        DockPanel.SetDock(headerLine, Dock.Top);
        dock.Children.Add(headerLine);
        if (d.Note.Length > 0)
        {
            var note = Muted(d.Note, 13, new Thickness(16, 10, 16, 0));
            DockPanel.SetDock(note, Dock.Top);
            dock.Children.Add(note);
        }
        var body = new Border { Padding = new Thickness(16) };
        var loading = Muted("Ouverture…");
        body.Child = loading;
        dock.Children.Add(body);
        _viewer.Children.Add(new Border { Child = dock, Background = Brush("Rd.PageAlt"), CornerRadius = new CornerRadius(10), ClipToBounds = true });

        var bytes = await store.ReadAsync(d);
        if (generation != _viewGeneration) return;
        body.Child = bytes is null
            ? Muted("Ce document n'est ni sur cet ordinateur ni joignable sur le serveur pour l'instant.")
            : d.IsPdf ? await PdfPagesAsync(bytes) : ImageView(bytes);
    }
}
