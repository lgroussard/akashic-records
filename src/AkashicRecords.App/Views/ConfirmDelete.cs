using System.Windows;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// Deletes:
//  - ToBin(question, table, id): the item goes to the « Corbeille Akashic » (AkashicBin) for 30 days at once, no
//    question asked; « Supprimé · Annuler » shows for a few seconds at the foot of the window (UndoToast) to take it back;
//  - ToBin(question): a yes/no question for a caller that puts the item away itself;
//  - Ask: what cannot be undone (items without a bin, « Vider la corbeille », « Supprimer définitivement »...),
//    "Non" being the default answer.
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

    /// <summary>Puts the item in the bin at once and offers « Annuler » for a few seconds. Always true (kept as a
    /// question's answer so the callers read the same); <paramref name="question"/> is no longer asked.</summary>
    public static bool ToBin(string question, string table, int id)
    {
        ToBinMany(table, [id]);
        return true;
    }

    /// <summary>Several items of one table to the bin at once (the Archives' selection bar), with one « Annuler ».</summary>
    public static void ToBinMany(string table, IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0) return;
        var bin = new AkashicBin(new SqliteConnectionFactory());
        foreach (var id in ids) bin.Put(table, id);
        var text = ids.Count == 1 ? "Supprimé · dans la corbeille Akashic" : $"{ids.Count} éléments supprimés · dans la corbeille Akashic";
        UndoToast.Show(text, "Annuler", () =>
        {
            var back = new AkashicBin(new SqliteConnectionFactory());
            var refused = ids.Select(id => back.Restore(table, id)).OfType<string>().ToList();
            // The section on screen shows what came back at once, as after a sync.
            Sync.SyncService.Instance.NotifyLocalChange();
            if (refused.Count > 0) MessageBox.Show(string.Join("\n\n", refused.Distinct()), "Annuler", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }
}
