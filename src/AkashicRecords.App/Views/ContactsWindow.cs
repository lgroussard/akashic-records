using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.App.Themes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Views;

/// <summary>
/// Calendrier › « Carnet »: friends' addresses. The cards in alphabetical order with a search field, « Copier » on each
/// address, and one form to add or change a card. In the calendar's own colours. Same on the phone (calendar/ContactsScreen.kt).
/// </summary>
public sealed class ContactsWindow : Window
{
    private readonly SectionStyler _style;
    private readonly ContactRepository _contacts = new(new SqliteConnectionFactory());
    private readonly StackPanel _cards = new();
    private readonly TextBox _search;
    private readonly DockPanel _listPage = new();
    private readonly Border _root = new() { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), ClipToBounds = true };
    private readonly ContentControl _page = new() { Margin = new Thickness(28, 20, 28, 24), Focusable = false };
    private bool _editing;

    public ContactsWindow(SectionStyler style, int? open = null)
    {
        _style = style;
        Title = "Carnet d'adresses";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(620, SystemParameters.WorkArea.Width);
        Height = Math.Min(700, SystemParameters.WorkArea.Height);
        _root.BorderBrush = Look("Rd.Line", "BorderStrongBrush");
        _root.Background = Look("Rd.Page", "AppBgBrush");
        _root.Child = _page;
        _root.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch (InvalidOperationException) { } };
        if (_style.Applied?["Rd.Font.Sans"] is FontFamily font) FontFamily = font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Content = _root;

        _search = Field("Chercher un nom, une ville…");
        _search.Margin = new Thickness(0, 14, 0, 14);
        _search.TextChanged += (_, _) => ShowCards();
        BuildListPage();
        ShowList();
        if (open is int id && _contacts.GetById(id) is { } contact) ShowForm(contact);

        // Cards from another device, or one brought back by « Annuler »: the list follows (a form being filled stays).
        void OnData(SyncReport _) { if (!_editing) ShowCards(); }
        Sync.SyncService.Instance.DataChanged += OnData;
        Closed += (_, _) => Sync.SyncService.Instance.DataChanged -= OnData;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (_editing) ShowList(); else Close();
        };
    }

    /// <summary>The card found by the global search, unless another one is being written.</summary>
    public void Open(int id)
    {
        if (!_editing && _contacts.GetById(id) is { } contact) ShowForm(contact);
    }

    internal void ShowFormForCapture() => ShowForm(null);

    // ---- The list ----

    private void BuildListPage()
    {
        var head = new DockPanel { LastChildFill = true };
        var close = Action("✕", Close);
        AutomationProperties.SetName(close, "Fermer");
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var add = Action("+ Ajouter", () => ShowForm(null), main: true);
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);
        head.Children.Add(Text("Carnet d'adresses", 22, FontWeights.Bold));
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_search, Dock.Top);
        _listPage.Children.Add(head);
        _listPage.Children.Add(_search);
        _listPage.Children.Add(new ScrollViewer { Content = _cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
    }

    private void ShowList()
    {
        _editing = false;
        ShowCards();
        _page.Content = _listPage;
    }

    private void ShowCards()
    {
        var all = _contacts.GetAll();
        var shown = all.Where(c => c.Matches(_search.Text)).ToList();
        _cards.Children.Clear();
        foreach (var contact in shown) _cards.Children.Add(Card(contact));
        if (shown.Count == 0)
            _cards.Children.Add(Muted(all.Count == 0 ? "Personne pour l'instant. « + Ajouter » pour noter une première adresse." : "Personne ne correspond."));
    }

    private Border Card(Contact contact)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(actions, Dock.Right);
        if (contact.Address.Length > 0)
        {
            Button copy = null!;
            copy = Action("Copier", () =>
            {
                try { Clipboard.SetText(contact.Address); ((TextBlock)copy.Content).Text = "Copié ✓"; }
                catch (System.Runtime.InteropServices.ExternalException) { ((TextBlock)copy.Content).Text = "Réessaie"; } // another app holds the clipboard
            });
            copy.ToolTip = "Copier l'adresse";
            AutomationProperties.SetName(copy, $"Copier l'adresse de {contact.Name}");
            actions.Children.Add(copy);
        }
        var edit = Action("Modifier", () => ShowForm(contact));
        AutomationProperties.SetName(edit, $"Modifier {contact.Name}");
        actions.Children.Add(edit);

        var lines = new StackPanel();
        lines.Children.Add(Text(contact.Name, 16, FontWeights.SemiBold));
        if (contact.Address.Length > 0) lines.Children.Add(Line(Text(contact.Address, 14)));
        var reach = string.Join("  ·  ", new[] { contact.Phone, contact.Email }.Where(x => x.Length > 0));
        if (reach.Length > 0) lines.Children.Add(Line(Muted(reach)));
        if (contact.Notes.Length > 0) lines.Children.Add(Line(Muted(contact.Notes)));

        return new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 10, 12), Margin = new Thickness(0, 0, 4, 10),
            Background = Look("Rd.Tint", "Surface1Brush"), Child = new DockPanel { Children = { actions, lines } },
        };

        static TextBlock Line(TextBlock t) { t.Margin = new Thickness(0, 4, 0, 0); return t; }
    }

    // ---- The form ----

    private void ShowForm(Contact? existing)
    {
        _editing = true;
        var before = existing ?? new Contact();
        var name = Field("Nom", before.Name);
        var address = Field("Adresse", before.Address, lines: 3);
        var phone = Field("Téléphone", before.Phone);
        var email = Field("Mail", before.Email);
        var notes = Field("Notes (code, étage…)", before.Notes, lines: 2);
        var missing = Muted("Il manque le nom.");
        missing.Visibility = Visibility.Hidden;

        void Save()
        {
            var typed = new Contact { Name = name.Text.Trim(), Address = Clean(address), Phone = phone.Text.Trim(), Email = email.Text.Trim(), Notes = Clean(notes) };
            if (typed.Name.Length == 0) { missing.Visibility = Visibility.Visible; name.Focus(); return; }
            if (existing is null) _contacts.Add(typed);
            // Deleted elsewhere while it was open here: what is on screen is kept, as a new card.
            else if (_contacts.GetById(existing.Id) is not { } now) _contacts.Add(typed);
            else
            {
                now.Name = Contact.KeepEdit(before.Name, typed.Name, now.Name);
                now.Address = Contact.KeepEdit(before.Address, typed.Address, now.Address);
                now.Phone = Contact.KeepEdit(before.Phone, typed.Phone, now.Phone);
                now.Email = Contact.KeepEdit(before.Email, typed.Email, now.Email);
                now.Notes = Contact.KeepEdit(before.Notes, typed.Notes, now.Notes);
                _contacts.Update(now);
            }
            ShowList();
        }

        var form = new StackPanel();
        form.Children.Add(Text(existing is null ? "Nouvelle adresse" : "Modifier", 22, FontWeights.Bold));
        foreach (var (label, field) in new[] { ("Nom", name), ("Adresse", address), ("Téléphone", phone), ("Mail", email), ("Notes (code, étage…)", notes) })
        {
            var title = Muted(label);
            title.Margin = new Thickness(0, 14, 0, 5);
            form.Children.Add(title);
            form.Children.Add(field);
        }
        form.Children.Add(missing);

        var foot = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        if (existing is not null)
        {
            var delete = Action("Supprimer", () =>
            {
                if (!ConfirmDelete.ToBin($"Supprimer « {existing.Name} » du carnet ?")) return;
                new AkashicBin(new SqliteConnectionFactory()).Put("Contact", existing.Id);
                ShowList();
            });
            foot.Children.Add(delete);
        }
        var save = Action("Enregistrer", Save, main: true);
        var cancel = Action("Annuler", ShowList);
        DockPanel.SetDock(save, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        foot.Children.Add(save);
        foot.Children.Add(cancel);
        DockPanel.SetDock(foot, Dock.Bottom);
        _page.Content = new DockPanel { Children = { foot, new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } } };
        Dispatcher.BeginInvoke(() => name.Focus(), System.Windows.Threading.DispatcherPriority.Input);

        static string Clean(TextBox box) => box.Text.Replace("\r\n", "\n").Trim();
    }

    // ---- Pieces ----

    private Brush Look(string nouveau, string classic) => _style.Brush(nouveau) ?? (Brush)Application.Current.FindResource(classic);
    private Brush Ink => Look("Rd.Ink", "TextBrush");

    private TextBlock Text(string text, double size, FontWeight? weight = null) =>
        new() { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };

    private TextBlock Muted(string text) =>
        new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Look("Rd.InkMuted", "TextMutedBrush") };

    private TextBox Field(string name, string value = "", int lines = 1)
    {
        var field = new TextBox
        {
            Text = value, FontSize = 14, Padding = new Thickness(10, 8, 10, 8), MinHeight = lines == 1 ? 38 : 22 + lines * 20, BorderThickness = new Thickness(1),
            AcceptsReturn = lines > 1, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center,
            Background = Look("Rd.Field", "Surface2Brush"), Foreground = Ink, CaretBrush = Ink, BorderBrush = Look("Rd.FieldLine", "BorderStrongBrush"),
        };
        AutomationProperties.SetName(field, name);
        if (value.Length == 0 && name.StartsWith("Chercher")) TextHint.SetText(field, name);
        return field;
    }

    private Button Action(string text, Action click, bool main = false)
    {
        var ink = main ? (_style.IsNew ? Look("Rd.OnAccent", "TextBrush") : Brushes.White) : Look("Rd.AccentText", "TextMutedBrush");
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = ink },
            Background = main ? Look("Rd.Accent", "AccentBrush") : Brushes.Transparent, Height = 34, Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand, Template = ButtonTemplate,
        };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    // Rounded; hovering and the keyboard's focus dim it a little, whatever its colours.
    private static readonly ControlTemplate ButtonTemplate = MakeButtonTemplate();

    private static ControlTemplate MakeButtonTemplate()
    {
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(MarginProperty, new TemplateBindingExtension(PaddingProperty));
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        foreach (var state in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var trigger = new Trigger { Property = state, Value = true };
            trigger.Setters.Add(new Setter(OpacityProperty, 0.7, "Bg"));
            template.Triggers.Add(trigger);
        }
        return template;
    }
}
