using System.Globalization;
using System.Windows.Data;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// Organisation › Transitions: the dates beside a step. Parameter "done" gives « fait le 9 déc. 2026 » (empty while the
// step is not done or its date is unknown), "tip" the tooltip with the day it was added, when known.
public sealed class StepDateLabelConverter : IValueConverter
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public static string Day(DateTime date) => date.ToString("d MMM yyyy", French);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not TransitionStep step) return "";
        if (parameter as string == "tip")
        {
            var added = step.CreatedAt is { } c ? $"Ajoutée le {Day(c)}" : "Date d'ajout inconnue";
            return (step.IsDone ? $"{added}\nCliquer pour changer la date" : added) + "\nAlt+↑ / Alt+↓ : déplacer l'étape";
        }
        return step.IsDone && step.DoneAt is { } d ? $"fait le {Day(d)}" : "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
