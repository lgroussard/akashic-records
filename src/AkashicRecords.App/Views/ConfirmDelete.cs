using System.Windows;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// Every delete that removes something the user wrote or imported asks first, "Non" being the default answer.
//  - ToBin: the item goes to the « Corbeille Akashic » (AkashicBin) for 30 days and can be restored from there;
//  - Ask: what cannot be undone (items without a bin, « Vider la corbeille », « Supprimer définitivement »...).
internal static class ConfirmDelete
{
    /// <summary>The line under every question whose item goes to the bin (the phone shows the same one).</summary>
    public const string BinLine = "Direction la corbeille Akashic (récupérable 30 jours).";

    public static bool Ask(string question) =>
        MessageBox.Show(question + "\n\nCette action est définitive.", "Supprimer",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public static bool ToBin(string question) =>
        MessageBox.Show(question + "\n\n" + BinLine, "Supprimer",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Asks <paramref name="question"/> and, on « Oui », puts the item in the bin. True when it went.</summary>
    public static bool ToBin(string question, string table, int id)
    {
        if (!ToBin(question)) return false;
        new AkashicBin(new SqliteConnectionFactory()).Put(table, id);
        return true;
    }
}
