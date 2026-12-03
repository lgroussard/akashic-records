using System.Windows;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// Adding something whose name is already taken (a work in the same category, a recipe, a budget category, a
// recueil) used to make a silent copy. Each of those adds now asks first, "Non" being the default answer, the
// way ConfirmDelete does for deletes. Names are compared without case or accents ("Crème" = "creme").
internal static class ConfirmDuplicate
{
    public static bool SameName(string? a, string? b) => TextFold.Fold(a?.Trim()) == TextFold.Fold(b?.Trim());

    // True when the add should go ahead: no existing name matches, or the user wants the copy anyway.
    // question: the whole sentence, e.g. « Une œuvre « Titanic » existe déjà. L'ajouter quand même ? ».
    public static bool Allows(IEnumerable<string> existingNames, string name, string question) =>
        !existingNames.Any(existing => SameName(existing, name))
        || MessageBox.Show(question, "Déjà présent", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
}
