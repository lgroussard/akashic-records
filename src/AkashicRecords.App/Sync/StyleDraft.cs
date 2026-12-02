using System.IO;
using System.Text.Json;
using AkashicRecords.App.Views;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Sync;

/// <summary>
/// A style being made from an album (« Créer un style… »): its name, its goal, its pictures with what Qwen3-VL said
/// and what the user chose. It lives as long as Akashic, whether its window is open or not: the analysis and the
/// training go on with the window closed (the corner card shows them, « Ouvrir » brings the window back), and it is
/// saved in the profile (encrypted, on the hub like its pictures) so it is found again after Akashic was closed. The pictures
/// themselves are not saved: they are read again from the album.
/// </summary>
public sealed class StyleDraft
{
    private static readonly Dictionary<int, StyleDraft> Drafts = new();

    /// <summary>The draft whose analysis or training is running (the card's « Ouvrir »).</summary>
    public static StyleDraft? Active { get; private set; }

    /// <summary>The last draft that analysed or trained (the card's « Ouvrir » once it is done).</summary>
    public static StyleDraft? Last { get; private set; }

    public enum Phase { Loading, Idle, Analysing, Training }

    public int AlbumId { get; }
    public string AlbumName { get; }
    public string Name { get; set; } = "";
    public string Goal { get; set; } = "";
    public List<StyleTrainer.Item> Items { get; } = new();
    public Phase Now { get; private set; } = Phase.Loading;
    public string Status { get; private set; } = "Lecture de l'album…";
    public double Fraction { get; private set; }

    /// <summary>Something changed (true: the list of pictures or what they say; false: only the status).</summary>
    public event Action<bool>? Changed;

    private CancellationTokenSource? _cancel;

    private StyleDraft(int albumId, string albumName) => (AlbumId, AlbumName) = (albumId, albumName);

    public static StyleDraft Get(int albumId, string albumName)
    {
        if (!Drafts.TryGetValue(albumId, out var draft))
        {
            draft = new StyleDraft(albumId, albumName);
            Drafts[albumId] = draft;
            _ = draft.LoadAsync();
        }
        return draft;
    }

    // Under media: kept on the hub only, like the profile's pictures (nothing on this computer's disk).
    private string SavedPath => Path.Combine("media", "drafts", $"style-{AlbumId}.json");

    private void Say(string status, double fraction, bool rows = false)
    {
        Status = status;
        Fraction = fraction;
        Changed?.Invoke(rows);
    }

    // ------------------------------------------------------------------ saved state

    private sealed record SavedItem(string Source, bool Detail, bool Keep, string Caption, bool Shows, bool HasFace, string View, int[]? Box, string? Error, string? FaceMask);
    private sealed record Saved(string Name, string Goal, List<SavedItem> Items);

    public void Save()
    {
        if (Now == Phase.Loading) return;
        var saved = new Saved(Name, Goal, Items.Select(i => new SavedItem(i.Source, i.Detail, i.Keep, i.Caption, i.Shows, i.HasFace, i.View, i.Box, i.Error,
            i.FaceMask is null ? null : Convert.ToBase64String(i.FaceMask))).ToList());
        try { MediaStorage.WriteBytes(SavedPath, JsonSerializer.SerializeToUtf8Bytes(saved)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Forget()
    {
        try { MediaStorage.DeleteFile(SavedPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Drafts.Remove(AlbumId);
    }

    private async Task LoadAsync()
    {
        Saved? saved = null;
        try
        {
            var bytes = await Task.Run(() => MediaStorage.ReadAllBytes(SavedPath));
            saved = JsonSerializer.Deserialize<Saved>(bytes);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
        if (saved is not null) (Name, Goal) = (saved.Name, saved.Goal);

        var photos = new PhotoRepository(new SqliteConnectionFactory()).GetByAlbum(AlbumId);
        for (var p = 0; p < photos.Count; p++)
        {
            Say($"Lecture de l'album… {p + 1} / {photos.Count}", (double)p / photos.Count);
            StyleTrainer.Item item;
            try { item = new StyleTrainer.Item { Source = photos[p].ImagePath, Png = await Task.Run(() => StyleTrainer.PrepareSource(photos[p].ImagePath)) }; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { continue; } // a video or an unreadable file
            Items.Add(item);
            if (saved?.Items.FirstOrDefault(s => !s.Detail && s.Source == item.Source) is not { } s) continue;
            (item.Keep, item.Caption, item.Shows, item.HasFace, item.View, item.Box, item.Error) = (s.Keep, s.Caption, s.Shows, s.HasFace, s.View, s.Box, s.Error);
            item.FaceMask = s.FaceMask is null ? null : Convert.FromBase64String(s.FaceMask);
            if (saved.Items.FirstOrDefault(d => d.Detail && d.Source == item.Source) is { } d && await Task.Run(() => StyleTrainer.CloseUp(item)) is { } close)
            {
                close.Keep = d.Keep;
                close.Caption = d.Caption;
                Items.Add(close);
            }
        }
        Now = Phase.Idle;
        var analysed = Items.Any(i => i.Caption.Length > 0);
        Say(Items.Count == 0 ? "Aucune image lisible dans cet album."
            : analysed ? Summary() : $"{Items.Count} image(s). Écris le but, puis « Analyser les images ».", 0, rows: true);
    }

    private string Summary() =>
        $"{Items.Count(i => i.Keep)} image(s) gardée(s) sur {Items.Count}. Vérifie, corrige les légendes, puis « Entraîner ».";

    // ------------------------------------------------------------------ analysis

    public async Task AnalyseAsync()
    {
        if (Now != Phase.Idle) return;
        Now = Phase.Analysing;
        Active = Last = this;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        Items.RemoveAll(i => i.Detail); // a new analysis starts from the album's pictures again
        Say("Analyse…", 0, rows: true);
        var originals = Items.ToList();
        try
        {
            for (var i = 0; i < originals.Count && !token.IsCancellationRequested; i++)
            {
                var line = $"Analyse {i + 1} / {originals.Count} (Qwen3-VL sur ce PC)";
                Say(line + "…", (double)i / originals.Count);
                TrainingIndicator.Working("Analyse des images", line, (double)i / originals.Count, canStop: true);
                await StyleTrainer.LookAsync(originals[i], Goal);
                // A close-up around where the goal is, right after its picture: the detail gets more pixels in training.
                if (originals[i].Shows && originals[i].Error is null && await Task.Run(() => StyleTrainer.CloseUp(originals[i])) is { } close)
                    Items.Insert(Items.IndexOf(originals[i]) + 1, close);
                Save();
                Changed?.Invoke(true);
            }
        }
        finally
        {
            Now = Phase.Idle;
            if (Active == this) Active = null;
            Save();
            var stopped = token.IsCancellationRequested;
            Say(stopped ? "Analyse arrêtée. « Analyser les images » la reprend du début." : Summary(), 1, rows: true);
            TrainingIndicator.Done(stopped ? "Analyse arrêtée" : "Analyse finie",
                stopped ? "Rouvre la fenêtre pour la relancer." : Summary(), canOpen: true);
        }
    }

    public void Stop()
    {
        if (Now == Phase.Analysing) _cancel?.Cancel();
        else if (Now == Phase.Training) _cancel?.Cancel();
    }

    // ------------------------------------------------------------------ training

    public async Task<string?> TrainAsync()
    {
        if (Now != Phase.Idle) return null;
        Now = Phase.Training;
        Active = Last = this;
        Save();
        _cancel = new CancellationTokenSource();
        var progress = new Progress<StyleTrainer.Progress>(p =>
        {
            if (p.Total > 0 && p.Step > 0) Say($"Étape {p.Step} / {p.Total}" + (p.Remaining.Length > 0 ? $" · reste {p.Remaining}" : ""), (double)p.Step / p.Total);
            else Say(p.Phase + "…", 0);
        });
        try
        {
            var style = await StyleTrainer.Instance.TrainAsync(Name, Items, progress, _cancel.Token);
            Forget();
            Say($"Style « {style.Name} » créé.", 1);
            return null;
        }
        catch (Exception ex)
        {
            Say(ex.Message, 0);
            return ex.Message;
        }
        finally
        {
            Now = Phase.Idle;
            if (Active == this) Active = null;
            Changed?.Invoke(false);
        }
    }
}
