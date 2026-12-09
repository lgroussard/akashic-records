using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// The fiche's « Évaluations »: one row per axis (its name, five stars, ✕), as the vision note asks (« éviter de réduire
// l'œuvre à une note globale »). Clicking a star sets that score; the add row's stars add the chosen or typed axis.
public partial class CollectionsView
{
    private const int MaxScore = 5;

    private void RefreshEvaluations()
    {
        if (_selectedFilm is null) return;

        var axesById = _axisRepository.GetAll().ToDictionary(a => a.Id);
        var evaluations = _evaluationRepository.GetByArtwork(_selectedFilm.Id)
            .Where(ev => axesById.ContainsKey(ev.AxisId))
            .OrderBy(ev => axesById[ev.AxisId].Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        EvaluationsPanel.Children.Clear();
        foreach (var ev in evaluations)
        {
            var axisId = ev.AxisId;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };

            var remove = new Button
            {
                Content = "✕", Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                Padding = new Thickness(8, 2, 4, 2), ToolTip = "Retirer cet axe de l'œuvre", VerticalAlignment = VerticalAlignment.Center,
            };
            remove.SetResourceReference(ForegroundProperty, "TextFaintBrush");
            var evaluationId = ev.Id;
            remove.Click += (_, _) => { _evaluationRepository.Delete(evaluationId); RefreshEvaluations(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            var stars = BuildStars(ev.Score, score =>
            {
                _evaluationRepository.Set(_selectedFilm.Id, axisId, score);
                RefreshEvaluations();
            });
            DockPanel.SetDock(stars, Dock.Right);
            row.Children.Add(stars);

            var name = new TextBlock
            {
                Text = axesById[axisId].Name, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0),
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            row.Children.Add(name);

            EvaluationsPanel.Children.Add(row);
        }

        NewAxisStars.Children.Clear();
        NewAxisStars.Children.Add(BuildStars(0, AddEvaluation));
    }

    // Five star buttons, [score] of them filled; hovering lights the stars up to the one under the mouse.
    private StackPanel BuildStars(int score, Action<int> onPick)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var buttons = new List<Button>();
        void Paint(int lit)
        {
            for (var i = 0; i < buttons.Count; i++)
            {
                buttons[i].Content = i < lit ? "★" : "☆";
                buttons[i].SetResourceReference(ForegroundProperty, i < lit ? "AccentBrush" : "TextFaintBrush");
            }
        }
        for (var i = 1; i <= MaxScore; i++)
        {
            var value = i;
            var star = new Button
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                FontSize = 18, Padding = new Thickness(2, 0, 2, 0), ToolTip = $"{value}/{MaxScore}",
            };
            star.MouseEnter += (_, _) => Paint(value);
            star.Click += (_, _) => onPick(value);
            buttons.Add(star);
            panel.Children.Add(star);
        }
        panel.MouseLeave += (_, _) => Paint(score);
        Paint(score);
        return panel;
    }

    private void AddEvaluation(int score)
    {
        if (_selectedFilm is null) return;

        var newAxisName = NewAxisNameInput.Text.Trim();
        int axisId;
        if (newAxisName.Length > 0)
        {
            // An axis of that name already there is reused (EvaluationAxis names are unique for the sync).
            var existing = _axisRepository.GetAll().FirstOrDefault(a => string.Equals(a.Name.Trim(), newAxisName, StringComparison.CurrentCultureIgnoreCase));
            axisId = existing?.Id ?? _axisRepository.Add(new EvaluationAxis { Name = newAxisName });
        }
        else if (AxisPicker.SelectedItem is EvaluationAxis selectedAxis)
        {
            axisId = selectedAxis.Id;
        }
        else
        {
            MessageBox.Show("Choisis un axe existant ou écris le nom d'un nouvel axe, puis clique sur une étoile.", "Évaluation",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _evaluationRepository.Set(_selectedFilm.Id, axisId, score);
        NewAxisNameInput.Clear();
        AxisPicker.ItemsSource = _axisRepository.GetAll();
        AxisPicker.SelectedItem = null;
        RefreshEvaluations();
    }
}
