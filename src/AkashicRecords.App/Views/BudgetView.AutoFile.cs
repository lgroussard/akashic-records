using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Budgeting;

namespace AkashicRecords.App.Views;

// « Toujours ranger ici ? »: after a row's category is changed by hand, a strip under that row offers to keep a rule for
// its shop (the name read from the label, editable), and to move the shop's other rows there too. Nothing happens
// unless « Toujours » is pressed; « Non merci » just closes it.
public partial class BudgetView
{
    private FrameworkElement? AutoFileStrip(BudgetTransaction t, BudgetCategory category)
    {
        if (BudgetKeyword.Suggest(t.Label) is not { } suggested) return null;
        if (BudgetAutoFile.AlreadyRemembered(suggested, category.Id, _ruleRepo)) return null;

        var strip = new Border
        {
            Background = TrackBrush(0x14), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 8, 6), Margin = new Thickness(0, 6, 0, 0)
        };
        var panel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        TextBlock Words(string text) => new()
        {
            Text = text, Foreground = (Brush)StyleRoot.FindResource("TextBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };

        var keyword = new TextBox
        {
            Text = suggested, MinWidth = 120, FontSize = 12, Padding = new Thickness(6, 2, 6, 2), VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)StyleRoot.FindResource("DarkTextBoxStyle"), ToolTip = "Le mot cherché dans les libellés : tu peux le raccourcir ou le corriger."
        };
        panel.Children.Add(Words("Toujours ranger"));
        panel.Children.Add(keyword);
        panel.Children.Add(Words($"dans {category.Name} ?") );

        var also = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0), IsChecked = false, FontSize = 12,
            Foreground = (Brush)StyleRoot.FindResource("TextBrush") };
        void CountOthers()
        {
            var n = keyword.Text.Trim().Length < 3 ? 0 : BudgetAutoFile.Others(keyword.Text, category.Id, t.Id, _txnRepo, _catRepo, _ruleRepo).Count;
            also.Content = n == 1 ? "et l'autre opération déjà là" : $"et les {n} autres opérations déjà là";
            also.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        CountOthers();
        keyword.TextChanged += (_, _) => CountOthers();
        panel.Children.Add(also);

        var yes = new Button { Content = "Toujours", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 6, 0), FontSize = 12,
            Style = (Style)StyleRoot.FindResource("PrimaryButtonStyle") };
        var no = new Button { Content = "Non merci", Padding = new Thickness(10, 3, 10, 3), FontSize = 12,
            Style = (Style)StyleRoot.FindResource("SecondaryButtonStyle") };
        panel.Children.Add(yes);
        panel.Children.Add(no);
        strip.Child = panel;

        no.Click += (_, _) => (strip.Parent as Panel)?.Children.Remove(strip);
        yes.Click += (_, _) =>
        {
            var word = keyword.Text.Trim();
            if (LabelMatcher.Fold(word).Length < 3) { keyword.Focus(); return; }
            var others = also.IsChecked == true && also.Visibility == Visibility.Visible
                ? BudgetAutoFile.Others(word, category.Id, t.Id, _txnRepo, _catRepo, _ruleRepo) : null;
            BudgetAutoFile.Remember(word, category.Id, others, _ruleRepo, _txnRepo);
            RefreshAll(); // the rows moved, the totals and the rules list
        };
        return strip;
    }
}
