using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// « Exporter les stats »: the current run's statistics and the finished runs' (RogueStats), with the names of the
// passives, legendaries and skills their ids stand for, as an indented JSON file in Documents\Akashic. Numbers and game
// terms only: nothing of the subject or its pictures goes in it.
public sealed partial class LadderView
{
    private void ExportStats()
    {
        if (_run is null) return;
        try
        {
            var run = _run;
            var text = "{\"exportedAt\":" + JsonSerializer.Serialize(DateTime.UtcNow.ToString("o"))
                + ",\"fields\":" + JsonSerializer.Serialize(RogueStats.Names)
                + ",\"passiveNames\":" + JsonSerializer.Serialize(RoguePassives.All.Select(p => p.Name))
                + ",\"legendNames\":" + JsonSerializer.Serialize(RogueLegends.All.Select(l => l.Name))
                + ",\"skillNames\":" + JsonSerializer.Serialize(SkillNames)
                + ",\"current\":" + run.Summary().ToJson()
                + ",\"currentState\":{\"phase\":" + run.Phase + ",\"room\":" + run.Room + ",\"gold\":" + JsonSerializer.Serialize(run.Gold)
                + ",\"life\":" + JsonSerializer.Serialize(run.Life) + ",\"farmKillsTotal\":" + run.FarmKills + "}"
                + ",\"history\":[" + string.Join(",", run.History.Select(h => h.ToJson())) + "]}";
            var pretty = JsonNode.Parse(text)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Akashic");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"stats-jeu-{DateTime.Now:yyyy-MM-dd-HHmm}.json");
            File.WriteAllText(path, pretty);
            if (_infoLine is not null) _infoLine.Text = "Stats exportées : " + path;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            if (_infoLine is not null) _infoLine.Text = "Export impossible : " + ex.Message;
        }
    }
}
