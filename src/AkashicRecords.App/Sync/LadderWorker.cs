using System.Diagnostics;
using System.Security.Cryptography;
using AkashicRecords.App.Views;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using SkiaSharp;

namespace AkashicRecords.App.Sync;

/// <summary>
/// Makes what the current Ladder game needs, on this computer, in the background (profile slot only): its stages and
/// tool tiers (the language model), the pictures of the round a little ahead of the play, the tools' icons. One thing
/// at a time, in this order: stages, missing tool tier, the picture the play is waiting for, icons, pictures ahead.
/// Everything goes through <see cref="ComfyUi"/> in its quiet mode (its own gate, nothing left in ComfyUI's folders,
/// prompts out of its history) and is stored in the slot (rows + slot files): nothing written anywhere else.
/// The phone does the same work through the compute box (see <see cref="LadderPrompts"/>).
/// </summary>
public sealed class LadderWorker
{
    public static LadderWorker Instance { get; } = new();

    private static readonly TimeSpan PauseAfterError = TimeSpan.FromMinutes(1);

    private int _running;
    private DateTime _pauseUntil = DateTime.MinValue;

    /// <summary>What is being made now ("" when idle), in plain French.</summary>
    public string Status { get; private set; } = "";

    /// <summary>The last failure, in plain French (null after a success).</summary>
    public string? Error { get; private set; }

    /// <summary>How long the last piece of each kind took (« étapes », « outils », « image », « icône »), in memory only.</summary>
    public Dictionary<string, TimeSpan> LastTook { get; } = new();

    /// <summary>Something changed (status, or a new row). Raised on a worker thread.</summary>
    public event Action? Changed;

    /// <summary>Starts a run of work if none is going (does nothing outside a slot).</summary>
    public void Kick()
    {
        if (!AppPaths.InSlot || DateTime.UtcNow < _pauseUntil) return;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try { while (await StepAsync()) { } }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
                Say("");
            }
        });
    }

    public bool Running => Volatile.Read(ref _running) != 0;

    private void Say(string status)
    {
        Status = status;
        Changed?.Invoke();
    }

    /// <summary>One piece of work; false when there is nothing to do (or it cannot be done now).</summary>
    private async Task<bool> StepAsync()
    {
        var repo = new LadderRepository(new SqliteConnectionFactory());
        var game = repo.Current();
        if (game is null) return false;
        if (ComfyUi.Instance.Missing() is { } missing) { Error = "Rien ne peut être préparé sur ce PC : " + missing; Changed?.Invoke(); return false; }
        if (StyleTrainer.Busy) { Say("La carte graphique est occupée : la suite attend."); return false; }
        var state = LadderState.FromJson(game.State, DateTime.UtcNow);
        try
        {
            var stages = repo.Stages(game.Id);
            if (stages.Count < LadderMath.Stages)
            {
                Say("Écriture des 15 étapes…");
                var parsed = await TimedAsync("étapes", () => AskAsync(LadderPrompts.StagesQuestion(game.Subject), LadderPrompts.ParseStages))
                             ?? throw new InvalidOperationException("les étapes reçues étaient illisibles, nouvel essai dans une minute.");
                repo.AddStages(game.Id, parsed);
                return Done();
            }

            var tools = repo.Tools(game.Id);
            var tiers = LadderRepository.ToolCount(tools) / LadderMath.TierSize;
            if (tiers < LadderMath.TiersWanted(state))
            {
                Say(tiers == 0 ? "Écriture des premiers outils…" : "Écriture d'une nouvelle série d'outils…");
                var wantCurrency = game.Currency.Length == 0;
                var earlier = tools.OrderBy(t => t.Index).Select(t => t.Name).ToList();
                var parsed = await TimedAsync("outils", () => AskAsync(LadderPrompts.ToolsQuestion(game.ToolTheme, tiers, earlier, wantCurrency), LadderPrompts.ParseTools))
                             ?? throw new InvalidOperationException("les outils reçus étaient illisibles, nouvel essai dans une minute.");
                repo.AddTier(game.Id, tiers, parsed.Tools);
                if (wantCurrency && parsed.Currency.Length > 0) repo.SetCurrency(game.Id, parsed.Currency);
                return Done();
            }

            var shots = repo.Shots(game.Id, state.Round);
            var ready = shots.Select(s => s.Stage).ToHashSet();
            var next = LadderMath.NextPictureToMake(state, ready);
            // The round's first picture comes first; then the icons (a few seconds each), so that pictures the play keeps
            // waiting for never hold them back; then the other pictures.
            if (next == 1) return await PictureAsync(repo, game, state.Round, next, stages, shots);
            if (tools.FirstOrDefault(t => t.IconPath.Length == 0) is { } bare) return await IconAsync(repo, game, bare);
            if (next > 0) return await PictureAsync(repo, game, state.Round, next, stages, shots);
            Error = null;
            return false;
        }
        catch (Exception ex)
        {
            Error = "La préparation s'est arrêtée : " + ex.Message;
            _pauseUntil = DateTime.UtcNow + PauseAfterError;
            Changed?.Invoke();
            return false;
        }
    }

    private bool Done()
    {
        Error = null;
        Changed?.Invoke();
        return true;
    }

    private async Task<T> TimedAsync<T>(string kind, Func<Task<T>> work)
    {
        var watch = Stopwatch.StartNew();
        var result = await work();
        LastTook[kind] = watch.Elapsed;
        return result;
    }

    // The language model, read with `parse`; asked a second time (worded a little differently) when unreadable.
    private static async Task<T?> AskAsync<T>(string question, Func<string, T?> parse) where T : class
    {
        var first = await ComfyUi.Instance.AskAsync(question, LadderPrompts.AnswerLength);
        if (parse(first) is { } ok) return ok;
        var again = await ComfyUi.Instance.AskAsync(question + "\nReply with one valid JSON object only, nothing before or after it.", LadderPrompts.AnswerLength);
        return parse(again);
    }

    private static async Task<(List<(string Name, string Icon)> Tools, string Currency)?> AskAsync(string question,
        Func<string, (List<(string Name, string Icon)> Tools, string Currency)?> parse)
    {
        var first = await ComfyUi.Instance.AskAsync(question, LadderPrompts.AnswerLength);
        if (parse(first) is { } ok) return ok;
        var again = await ComfyUi.Instance.AskAsync(question + "\nReply with one valid JSON object only, nothing before or after it.", LadderPrompts.AnswerLength);
        return parse(again);
    }

    /// <summary>
    /// The profile's styles named in `source` (the subject for the pictures, the tool theme for the icons) go with the
    /// sentence: their names are added when the AI's text dropped them, and ComfyUi then applies the styles the
    /// sentence calls (their files, triggers and words), as for any picture made in the profile. Same on the phone.
    /// </summary>
    internal static string Named(string prompt, string source)
    {
        var styles = new StyleRepository(new SqliteConnectionFactory()).GetAll();
        var missing = StyleMatch.Called(source, styles)
            .Where(s => StyleMatch.Called(prompt, new[] { s }).Count == 0).Select(s => s.Name.Trim()).ToList();
        return missing.Count == 0 ? prompt : prompt.TrimEnd().TrimEnd('.') + ". " + string.Join(", ", missing) + ".";
    }

    private async Task<bool> PictureAsync(LadderRepository repo, LadderGame game, int round, int stage, List<LadderStage> stages, List<LadderShot> shots)
    {
        Say($"Image {stage} en préparation…");
        var target = stages.First(s => s.Position == stage);
        byte[] png;
        var watch = Stopwatch.StartNew();
        if (stage == 1)
        {
            var made = await ComfyUi.Instance.GenerateAsync(Named(LadderPrompts.FirstPicturePrompt(target), game.Subject), LadderPrompts.PictureSide, LadderPrompts.PictureSide, 1,
                null);
            png = made[0];
        }
        else
        {
            var before = shots.First(s => s.Stage == stage - 1);
            var picture = await Task.Run(() => MediaStorage.ReadAllBytes(before.ImagePath));
            try
            {
                var made = await ComfyUi.Instance.RunAsync(new ComfyUi.EditInput("edit", picture, Named(LadderPrompts.EditPrompt(target), game.Subject), null, null, false, 1, "qwen", null,
                    KeepColors: true, Styles: null), null);
                png = made[0];
            }
            finally { CryptographicOperations.ZeroMemory(picture); }
        }
        LastTook["image"] = watch.Elapsed;
        var jpeg = await Task.Run(() => SlotCompute.Jpeg(png));
        CryptographicOperations.ZeroMemory(png);
        repo.AddShot(game.Id, round, stage, LadderRepository.StorePicture(jpeg));
        CryptographicOperations.ZeroMemory(jpeg);
        return Done();
    }

    private async Task<bool> IconAsync(LadderRepository repo, LadderGame game, LadderTool tool)
    {
        Say($"Icône « {tool.Name} » en préparation…");
        var watch = Stopwatch.StartNew();
        var made = await ComfyUi.Instance.GenerateAsync(Named(LadderPrompts.IconPrompt(tool), game.ToolTheme), LadderPrompts.IconSide, LadderPrompts.IconSide, 1, null);
        LastTook["icône"] = watch.Elapsed;
        var jpeg = await Task.Run(() => Small(made[0], LadderPrompts.IconStoredSide));
        CryptographicOperations.ZeroMemory(made[0]);
        repo.SetIcon(tool.Id, LadderRepository.StorePicture(jpeg));
        CryptographicOperations.ZeroMemory(jpeg);
        return Done();
    }

    private static byte[] Small(byte[] png, int side)
    {
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidOperationException("Icône illisible.");
        using var scaled = bitmap.Resize(new SKImageInfo(side, side), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var image = SKImage.FromBitmap(scaled);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, ImageEditing.JpegQuality) ?? throw new InvalidOperationException("Encodage JPEG impossible.");
        return data.ToArray();
    }
}
