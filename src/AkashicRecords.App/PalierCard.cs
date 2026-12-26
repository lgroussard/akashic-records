using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App;

/// <summary>The one question of Organisation (« Vegan · au travail : tu dois encore y penser ? »), a small card at the bottom
/// right of the desktop. When it may show is decided by <see cref="Paliers"/> (once a week at most, silent once ignored
/// twice); it makes no sound and takes no focus. MainWindow gives it its level and saves the answers.</summary>
public sealed class PalierCard : Window
{
    private readonly Themes.WidgetStyler _styler;
    private readonly Border _card;
    private bool _exiting;

    /// <summary>An answer of the question (Paliers.Often…), or an offer taken (true) or put off (false).</summary>
    public event Action<int>? Answered;
    public event Action<bool>? OfferAnswered;
    /// <summary>✕: nothing more today.</summary>
    public event Action? Dismissed;

    public PalierCard(AppConfig config)
    {
        Title = "Palier";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = false; // on the desktop, never over what the user is doing
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Themes/ClassicWidget.xaml", UriKind.Relative) });
        _card = new Border { Width = 350, BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 14, 15) };
        _card.SetResourceReference(Border.BackgroundProperty, "W.Bg");
        _card.SetResourceReference(Border.BorderBrushProperty, "W.Line");
        _card.SetResourceReference(Border.CornerRadiusProperty, "W.Radius");
        _card.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "W.Font");
        Content = _card;
        var aliases = Themes.WidgetStyler.CommonAliases.Where(a => a.Item1 is not ("W.Bg" or "W.Line"))
            .Concat([("W.Bg", "Rd.Org.ReminderBg"), ("W.Line", "Rd.Org.ReminderLine")]).ToArray();
        _styler = new Themes.WidgetStyler(_card, Themes.RedesignTheme.Section.Organisation, config, Themes.WidgetStyler.NouveauValues(title: 16), aliases);
        _styler.Apply();
        SizeChanged += (_, _) => PlaceBottomRight();
        Closing += (_, e) =>
        {
            if (_exiting) return;
            e.Cancel = true;
            Hide();
            Dismissed?.Invoke();
        };
    }

    public void ApplyWidgetStyle() => _styler.Apply();

    public void ForceClose()
    {
        _exiting = true;
        Close();
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 20;
        Top = area.Bottom - ActualHeight - 20;
    }

    public void ShowQuestion(string transition, string level) =>
        Fill(transition, level, "Tu dois encore y penser ?", Paliers.Answers.Select((text, i) => (text, (Action)(() => Answered?.Invoke(i)))).ToArray());

    public void ShowOffer(string transition, string level, string question, string yes, string no) =>
        Fill(transition, level, question, (yes, () => OfferAnswered?.Invoke(true)), (no, () => OfferAnswered?.Invoke(false)));

    private void Fill(string transition, string level, string question, params (string Text, Action Click)[] choices)
    {
        var close = new Button { Content = "✕", ToolTip = "Fermer", VerticalAlignment = VerticalAlignment.Top, Style = (Style)FindResource("W.IconButton") };
        close.Click += (_, _) => { Hide(); Dismissed?.Invoke(); };
        var where = Text($"{transition} · {level}", "W.Header", 12);
        where.VerticalAlignment = VerticalAlignment.Center;
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(where);
        var ask = Text(question, "W.Ink", 16);
        ask.FontWeight = FontWeights.SemiBold;
        ask.Margin = new Thickness(0, 6, 0, 12);
        var row = new WrapPanel();
        foreach (var (text, click) in choices) row.Children.Add(Choice(text, click));
        _card.Child = new StackPanel { Children = { head, ask, row } };
    }

    private static TextBlock Text(string text, string ink, double size)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return block;
    }

    // A rounded answer; a Border with a keyboard focus of its own, so the card needs no template.
    private static FrameworkElement Choice(string text, Action click)
    {
        var label = Text(text, "W.ButtonInk", 13);
        label.FontWeight = FontWeights.SemiBold;
        var pill = new Border
        {
            Child = label, CornerRadius = new CornerRadius(17), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 4),
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Focusable = true,
        };
        pill.SetResourceReference(Border.BackgroundProperty, "W.TileHover");
        pill.SetResourceReference(Border.BorderBrushProperty, "W.Line");
        pill.MouseEnter += (_, _) => { pill.SetResourceReference(Border.BackgroundProperty, "W.ButtonHoverBg"); label.SetResourceReference(TextBlock.ForegroundProperty, "W.ButtonHoverInk"); };
        pill.MouseLeave += (_, _) => { pill.SetResourceReference(Border.BackgroundProperty, "W.TileHover"); label.SetResourceReference(TextBlock.ForegroundProperty, "W.ButtonInk"); };
        pill.MouseLeftButtonUp += (_, _) => click();
        pill.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) click(); };
        System.Windows.Automation.AutomationProperties.SetName(pill, text);
        return pill;
    }
}
