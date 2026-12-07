using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// Choosing an Archives album: « Sans album », one of the albums, or « Nouvel album… » (named here, created when
/// confirmed). Used by « Déplacer vers… » (several photos at once) and « Garder comme photo à part ».
/// </summary>
public sealed class AlbumPickerWindow : Window
{
    /// <summary>What was chosen: the album's id, null for « Sans album ».</summary>
    public sealed record Choice(int? AlbumId, string Name);

    private readonly List<(RadioButton Button, int? AlbumId, string Name)> _rows = new();
    private readonly RadioButton _newRow;
    private readonly TextBox _newName;
    private readonly TextBlock _error;

    public Choice? Result { get; private set; }

    /// <summary>Asks; null when cancelled. `current`: the album selected at first (null = « Sans album »).</summary>
    public static Choice? Pick(DependencyObject? from, string title, string question, int? current, string confirm = "Déplacer")
    {
        var owner = from is null ? null : from as Window ?? GetWindow(from);
        var window = new AlbumPickerWindow(title, question, current, confirm) { Owner = owner };
        if (owner is null) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return window.ShowDialog() == true ? window.Result : null;
    }

    /// <summary>Headless capture (App --screenshot Albums): the window as « Déplacer vers… » opens it, not shown modally.</summary>
    internal static AlbumPickerWindow ForScreenshot(string title, string question)
    {
        var window = new AlbumPickerWindow(title, question, null, "Déplacer") { SizeToContent = SizeToContent.Manual, Width = 440, Height = 400 };
        // A capture has nothing behind the window: its (slightly see-through) background is drawn opaque, as on screen.
        if (window.Background is SolidColorBrush { Color: var c } && window.Content is Border panel)
            panel.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        return window;
    }

    private AlbumPickerWindow(string title, string question, int? current, string confirm)
    {
        Title = title;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Find("AppBgBrush") ?? Brushes.White;
        Foreground = Find("TextBrush") ?? Brushes.Black;

        var stack = new StackPanel { MinWidth = 320 };
        stack.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(0, 0, 0, 12), FontSize = 13 });

        var list = new StackPanel();
        AddRow(list, "Sans album", null, current is null);
        // A put-away album (« Albums rangés ») is not offered, unless the photo is already in it.
        foreach (var album in new PhotoAlbumRepository(new SqliteConnectionFactory()).GetAll()
                     .Where(a => !a.IsHidden || a.Id == current).OrderBy(a => a.Name, FrenchOrder.Comparer))
            AddRow(list, album.Name, album.Id, current == album.Id);

        _newRow = new RadioButton { Content = "Nouvel album…", GroupName = "album", Foreground = Foreground, Margin = new Thickness(0, 6, 0, 4), FontSize = 13 };
        _newName = new TextBox { Margin = new Thickness(22, 0, 0, 0), IsEnabled = false, MinWidth = 220 };
        if (TryFindResource("DarkTextBoxStyle") is Style textStyle) _newName.Style = textStyle;
        TextHint.SetText(_newName, "Nom du nouvel album");
        _newRow.Checked += (_, _) => { _newName.IsEnabled = true; _newName.Focus(); };
        _newRow.Unchecked += (_, _) => _newName.IsEnabled = false;
        _newName.GotKeyboardFocus += (_, _) => _newRow.IsChecked = true;
        list.Children.Add(_newRow);
        list.Children.Add(_newName);

        stack.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _error = new TextBlock { Foreground = Find("TextMutedBrush") ?? Brushes.Gray, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        stack.Children.Add(_error);

        var ok = new Button
        {
            Content = confirm, Padding = new Thickness(14, 6, 14, 6), Cursor = Cursors.Hand, IsDefault = true,
            Style = TryFindResource("PrimaryButtonStyle") as Style,
        };
        ok.Click += (_, _) => Confirm();
        var cancel = new Button
        {
            Content = "Annuler", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, IsCancel = true,
            Style = TryFindResource("SecondaryButtonStyle") as Style,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        Content = new Border { Padding = new Thickness(20), Child = stack };
    }

    private void AddRow(Panel list, string name, int? albumId, bool selected)
    {
        var button = new RadioButton { Content = name, GroupName = "album", IsChecked = selected, Foreground = Foreground, Margin = new Thickness(0, 3, 0, 3), FontSize = 13 };
        list.Children.Add(button);
        _rows.Add((button, albumId, name));
    }

    private void Confirm()
    {
        if (_newRow.IsChecked == true)
        {
            var name = _newName.Text.Trim();
            if (name.Length == 0) { Say("Donne un nom au nouvel album."); return; }
            var albums = new PhotoAlbumRepository(new SqliteConnectionFactory());
            var existing = albums.GetAll().FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            var id = existing?.Id ?? albums.Add(new PhotoAlbum { Name = name, CreatedAt = DateTime.Now });
            if (existing is { IsHidden: true }) albums.SetHidden(existing.Id, false); // named again: it comes back out
            Result = new Choice(id, existing?.Name ?? name);
            DialogResult = true;
            return;
        }
        var row = _rows.FirstOrDefault(r => r.Button.IsChecked == true);
        if (row.Button is null) { Say("Choisis un album."); return; }
        Result = new Choice(row.AlbumId, row.Name);
        DialogResult = true;
    }

    private void Say(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }

    private static Brush? Find(string key) => Application.Current.TryFindResource(key) as Brush;
}
