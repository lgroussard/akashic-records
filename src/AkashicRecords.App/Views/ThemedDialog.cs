using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AkashicRecords.App.Views;

/// <summary>
/// The small modal dialogs built in code (a name to type, a short form), in the app's look instead of a plain white
/// Windows box: the caller's section tokens in the Nouveau style (pass its <see cref="Themes.SectionStyler.Applied"/>),
/// the classic dark surfaces otherwise. Centred on the owner, title inside, buttons right-aligned « Annuler » then the
/// primary one (Entrée / Échap work as usual).
/// </summary>
public static class ThemedDialog
{
    /// <summary>A modal text prompt; the text typed, or null when cancelled.</summary>
    public static string? AskText(FrameworkElement owner, ResourceDictionary? theme, string title, string label, string initial)
    {
        var window = BuildTextPrompt(owner, theme, title, label, initial, out var textBox);
        window.Loaded += (_, _) => { textBox.Focus(); textBox.SelectAll(); };
        return window.ShowDialog() == true ? textBox.Text : null;
    }

    /// <summary>The text prompt's window, not shown (<see cref="AskText"/>; captures show it without a modal loop).</summary>
    public static Window BuildTextPrompt(FrameworkElement? owner, ResourceDictionary? theme, string title, string label, string initial, out TextBox textBox)
    {
        textBox = Field(initial);
        var body = new StackPanel { Children = { Label(label), textBox } };
        return Build(owner, theme, title, body, "OK");
    }

    /// <summary>Shows a dialog around <paramref name="body"/>; true when the primary button (or Entrée) closed it.</summary>
    public static bool Show(FrameworkElement owner, ResourceDictionary? theme, string title, UIElement body, string primary, UIElement? focus = null, Func<string?>? validate = null)
    {
        var window = Build(owner, theme, title, body, primary, validate);
        if (focus is not null) window.Loaded += (_, _) => focus.Focus();
        return window.ShowDialog() == true;
    }

    /// <summary>The dialog's window around <paramref name="body"/>, not shown.</summary>
    // validate: returns what is wrong (shown in red, the dialog stays open so nothing typed is lost) or null to close.
    public static Window Build(FrameworkElement? owner, ResourceDictionary? theme, string title, UIElement body, string primary, Func<string?>? validate = null)
    {
        var ownerWindow = owner is null ? null : owner as Window ?? Window.GetWindow(owner);
        var window = new Window
        {
            Title = title,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            Owner = ownerWindow,
            Topmost = ownerWindow?.Topmost ?? false,
            WindowStartupLocation = ownerWindow is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (theme is not null)
        {
            window.Resources.MergedDictionaries.Add(theme);
            if (theme.Contains("Rd.Font.Sans")) window.SetResourceReference(Control.FontFamilyProperty, "Rd.Font.Sans");
        }
        window.SetResourceReference(Control.BackgroundProperty, "Surface1Brush");
        window.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) window.DragMove(); };

        var heading = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14), TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        var cancel = new Button { Content = "Annuler", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButtonStyle");
        var ok = new Button { Content = primary, IsDefault = true, MinWidth = 90 };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButtonStyle");
        var error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)) };
        ok.Click += (_, _) =>
        {
            if (validate?.Invoke() is { } problem) { error.Text = problem; error.Visibility = Visibility.Visible; return; }
            window.DialogResult = true;
        };

        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 18, 20, 18),
            Child = new StackPanel
            {
                Width = 340,
                Children =
                {
                    heading,
                    body,
                    error,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 16, 0, 0), Children = { cancel, ok },
                    },
                },
            },
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        window.Content = frame;
        return window;
    }

    /// <summary>A field's label: 12 px, muted, above its field.</summary>
    public static TextBlock Label(string text, double top = 0)
    {
        var label = new Emoji.Wpf.TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 6) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return label;
    }

    /// <summary>A text field in the app's look.</summary>
    public static TextBox Field(string text = "")
    {
        var box = new TextBox { Text = text };
        box.SetResourceReference(FrameworkElement.StyleProperty, "DarkTextBoxStyle");
        return box;
    }
}
