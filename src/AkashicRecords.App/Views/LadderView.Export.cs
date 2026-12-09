using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// « Exporter les stats »: the current run's statistics and the finished runs' (RogueStats), with the names of the
// passives, legendaries and skills their ids stand for, as indented JSON shown in a window of the app (selectable,
// « Copier » puts it on the clipboard). No file is written and nothing is opened outside the app. Numbers and game
// terms only: nothing of the subject or its pictures goes in it.
public sealed partial class LadderView
{
    private void ExportStats()
    {
        if (_run is null) return;
        string pretty;
        try { pretty = StatsJson(_run); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            if (_infoLine is not null) _infoLine.Text = "Export impossible : " + ex.Message;
            return;
        }
        var box = new TextBox
        {
            Text = pretty, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 12, Width = 640, Height = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent, BorderThickness = new Thickness(1),
        };
        box.SetResourceReference(ForegroundProperty, "TextBrush");
        if (!ThemedDialog.Show(this, _styler.Applied, "Stats de la run", box, "Copier", box)) return;
        try { Clipboard.SetText(pretty); if (_infoLine is not null) _infoLine.Text = "Stats copiées."; }
        catch (System.Runtime.InteropServices.ExternalException) { if (_infoLine is not null) _infoLine.Text = "Le presse-papiers est occupé : réessaie."; }
    }

    private string StatsJson(RogueRun run)
    {
        var text = "{\"exportedAt\":" + JsonSerializer.Serialize(DateTime.UtcNow.ToString("o"))
            + ",\"fields\":" + JsonSerializer.Serialize(RogueStats.Names)
            + ",\"passiveNames\":" + JsonSerializer.Serialize(RoguePassives.All.Select(p => p.Name))
            + ",\"legendNames\":" + JsonSerializer.Serialize(RogueLegends.All.Select(l => l.Name))
            + ",\"skillNames\":" + JsonSerializer.Serialize(SkillNames)
            + ",\"current\":" + run.Summary().ToJson()
            + ",\"currentState\":{\"phase\":" + run.Phase + ",\"room\":" + run.Room + ",\"gold\":" + JsonSerializer.Serialize(run.Gold)
            + ",\"life\":" + JsonSerializer.Serialize(run.Life) + ",\"farmKillsTotal\":" + run.FarmKills + "}"
            + ",\"history\":[" + string.Join(",", run.History.Select(h => h.ToJson())) + "]}";
        return JsonNode.Parse(text)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
