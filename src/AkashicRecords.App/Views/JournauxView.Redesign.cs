using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau, the shapes of the Art tabs the styles cannot reach (see ApplyStyleDictionary).
public partial class JournauxView
{
    private bool? _poetryArrangedNew;
    private readonly Dictionary<UIElement, (Thickness Margin, HorizontalAlignment Alignment)> _poemRowClassic = new();

    // Poésie: the page gets the window's side margins, and the poem's organisational row (recueil, tags, image,
    // observations, delete) moves into a right-hand column, one item under the other — the mockup's side notes.
    // Classique: everything back where it was, with its own margins.
    private void ArrangePoetry(bool isNew)
    {
        if (_poetryArrangedNew == isNew) return;
        _poetryArrangedNew = isNew;
        PoetryRoot.Margin = isNew ? new Thickness(28, 0, 28, 0) : new Thickness(0);

        if (_poemRowClassic.Count == 0)
            foreach (var child in PoemOrganisationRow.Children.OfType<FrameworkElement>())
                _poemRowClassic[child] = (child.Margin, child.HorizontalAlignment);

        PoemSideColumn.Width = isNew ? new GridLength(230) : new GridLength(0);
        Grid.SetRow(PoemOrganisationRow, isNew ? 1 : 5);
        Grid.SetColumn(PoemOrganisationRow, isNew ? 1 : 0);
        Grid.SetRowSpan(PoemOrganisationRow, isNew ? 4 : 1);
        PoemOrganisationRow.Orientation = isNew ? Orientation.Vertical : Orientation.Horizontal;
        PoemOrganisationRow.Margin = isNew ? new Thickness(24, 28, 0, 0) : new Thickness(0, 12, 0, 0);
        PoemOrganisationRow.VerticalAlignment = isNew ? VerticalAlignment.Top : VerticalAlignment.Center;
        foreach (var child in PoemOrganisationRow.Children.OfType<FrameworkElement>())
        {
            var (margin, alignment) = _poemRowClassic[child];
            child.Margin = isNew ? new Thickness(0, 0, 0, child is TextBlock ? 4 : 14) : margin;
            child.HorizontalAlignment = isNew ? HorizontalAlignment.Left : alignment;
        }
    }

    // The catch-all and « ＋ Nouveau recueil » covers: the classic hatch, or in Nouveau the section's plain cover
    // (Rd.Poesie.PlainCover), so their white titles read on a light page too.
    private System.Windows.Media.Brush ShelfHatchBrush =>
        _appliedDictionary?["Rd.Poesie.PlainCover"] as System.Windows.Media.Brush ?? HatchedPatternBrush;

    // « LOIRE · 28 NOVEMBRE 2026 » under the poem's title (shown in Nouveau only, see PoemMetaStyle).
    private void UpdatePoemMeta(Poem? poem)
    {
        if (poem is null)
        {
            PoemMetaText.Text = "";
            return;
        }
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        var recueil = poem.RecueilId is { } id ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == id)?.Title : null;
        var date = poem.CreatedAt.ToString("d MMMM yyyy", fr);
        PoemMetaText.Text = (recueil is { Length: > 0 } ? recueil + "  ·  " + date : date).ToUpper(fr);
    }
}
