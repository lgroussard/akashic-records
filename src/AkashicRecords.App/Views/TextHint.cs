using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace AkashicRecords.App.Views;

// Hint text shown inside an empty text box (« Nom du recueil », « Ajouter une tâche »…), in both looks:
//   <TextBox views:TextHint.Text="Nom du recueil" …/>      or      TextHint.SetText(box, "…") in code.
// Drawn in the box's own text colour, faded, where the typed text starts; gone as soon as something is typed.
// It is an adorner on the text itself (inside the box's own scroll area), so it lives and hides with the box,
// never draws over an overlay or a pop-up, follows the box's font, and survives a style switch (new template).
public static class TextHint
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TextHint), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    // Bound to the box's own Template: a new template (Classique ↔ Nouveau) means a new text area to adorn.
    private static readonly DependencyProperty TrackedTemplateProperty = DependencyProperty.RegisterAttached(
        "TrackedTemplate", typeof(ControlTemplate), typeof(TextHint),
        new PropertyMetadata(null, (d, _) => Reattach((TextBox)d)));

    private static readonly DependencyProperty AdornerProperty = DependencyProperty.RegisterAttached(
        "Adorner", typeof(HintAdorner), typeof(TextHint), new PropertyMetadata(null));

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        if (e.OldValue is null && e.NewValue is not null)
        {
            box.Loaded += (_, _) => Reattach(box);
            box.TextChanged += (_, _) => (box.GetValue(AdornerProperty) as HintAdorner)?.InvalidateVisual();
            BindingOperations.SetBinding(box, TrackedTemplateProperty,
                new Binding(nameof(Control.Template)) { RelativeSource = RelativeSource.Self });
        }
        Reattach(box);
    }

    private static void Reattach(TextBox box)
    {
        // After the template is applied and laid out, the text area exists.
        box.Dispatcher.BeginInvoke(() => Attach(box), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static void Attach(TextBox box)
    {
        var old = box.GetValue(AdornerProperty) as HintAdorner;
        box.ApplyTemplate();
        var host = box.Template?.FindName("PART_ContentHost", box) as ScrollViewer;
        var textArea = host?.Content as UIElement;
        if (old is not null && ReferenceEquals(old.AdornedElement, textArea) && old.Parent is not null)
        {
            old.InvalidateVisual();
            return;
        }
        if (old is not null) (old.Parent as AdornerLayer)?.Remove(old);
        box.ClearValue(AdornerProperty);
        if (textArea is null || GetText(box) is not { Length: > 0 }) return;
        var layer = AdornerLayer.GetAdornerLayer(textArea);
        if (layer is null) return;
        var adorner = new HintAdorner(textArea, box);
        layer.Add(adorner);
        box.SetValue(AdornerProperty, adorner);
    }

    private sealed class HintAdorner : Adorner
    {
        private readonly TextBox _box;

        // The box's colour and font, bound so a theme or style switch redraws the hint.
        private static readonly DependencyProperty InkProperty = DependencyProperty.Register(
            "Ink", typeof(Brush), typeof(HintAdorner), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
            "Size", typeof(double), typeof(HintAdorner), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty FamilyProperty = DependencyProperty.Register(
            "Family", typeof(FontFamily), typeof(HintAdorner), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty HintProperty = DependencyProperty.Register(
            "Hint", typeof(string), typeof(HintAdorner), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public HintAdorner(UIElement textArea, TextBox box) : base(textArea)
        {
            _box = box;
            IsHitTestVisible = false;
            SetBinding(InkProperty, new Binding(nameof(Control.Foreground)) { Source = box });
            SetBinding(SizeProperty, new Binding(nameof(Control.FontSize)) { Source = box });
            SetBinding(FamilyProperty, new Binding(nameof(Control.FontFamily)) { Source = box });
            SetBinding(HintProperty, new Binding { Path = new PropertyPath(TextProperty), Source = box });
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_box.Text.Length > 0 || GetValue(HintProperty) is not string { Length: > 0 } hint) return;
            var ink = (GetValue(InkProperty) as Brush)?.CloneCurrentValue() ?? Brushes.Gray;
            ink.Opacity = 0.6;
            var width = Math.Max(0, AdornedElement.RenderSize.Width - 4);
            var text = new FormattedText(hint, CultureInfo.CurrentUICulture, _box.FlowDirection,
                new Typeface((FontFamily)GetValue(FamilyProperty) ?? _box.FontFamily, _box.FontStyle, _box.FontWeight, _box.FontStretch),
                (double)GetValue(SizeProperty), ink, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                Trimming = TextTrimming.CharacterEllipsis,
            };
            if (width > 0) text.MaxTextWidth = width;
            if (_box.TextWrapping == TextWrapping.NoWrap) text.MaxLineCount = 1;
            // The typed text starts 2 px in (the box's own inner margin).
            dc.DrawText(text, new Point(2, 0));
        }
    }
}
