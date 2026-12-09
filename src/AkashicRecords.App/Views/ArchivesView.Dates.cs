using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// Photos imported before the import read their date (2026-12-09) have none: once per device, the date inside each
// file is read (PhotoTakenDate) and kept. Synced like any edit, so the phone gets the dates too. Done once: a marker
// file beside the database (not a setting: the open windows save their own copy of the settings and would undo it).
public partial class ArchivesView
{
    private static bool _datesFilling;

    private static string DatesFilledMarker => Path.Combine(AppContext.BaseDirectory, "data", "photo-dates-filled.txt");

    private async Task FillMissingDatesOnceAsync()
    {
        if (_datesFilling || AppPaths.InSlot) return; // a profile's files are encrypted: not read by Windows
        if (File.Exists(DatesFilledMarker)) return;
        _datesFilling = true;
        try
        {
            var filled = 0;
            foreach (var photo in _photoRepo.GetAll().Where(p => p.TakenDate is null).ToList())
            {
                var full = MediaStorage.ResolveFullPath(photo.ImagePath);
                if (!File.Exists(full)) continue;
                if (await PhotoTakenDate.ReadAsync(full) is not { } taken) continue;
                _photoRepo.UpdateMetadata(photo.Id, photo.Title, photo.Description, taken, photo.Tags);
                filled++;
            }
            File.WriteAllText(DatesFilledMarker, $"{DateTime.Now:O} : {filled} date(s) de photo retrouvée(s).");
            if (filled > 0) RefreshGrid();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { _datesFilling = false; }
    }
}
