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
public sealed partial class LadderWorker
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

    /// <summary>The headless captures: nothing is made.</summary>
    internal bool Off { get; set; }

    /// <summary>Starts a run of work if none is going (does nothing outside a slot).</summary>
    public void Kick()
    {
        if (Off || !AppPaths.InSlot || DateTime.UtcNow < _pauseUntil) return;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            // The game's work is background work: what the user asks elsewhere goes first (ComfyUi.EnterAsync).
            ComfyUi.Background.Value = true;
            try { while (await StepAsync()) { } }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
                Say(_yielded ? YieldedText : "");
                // What it stepped aside for may already be done (its end came before this loop stopped).
                if (_yielded && !ComfyUi.Instance.UserWaiting && !ComfyUi.Instance.Busy)
                {
                    _yielded = false;
                    Kick();
                }
            }
        });
    }

    private const string YieldedText = "Tes autres demandes passent d'abord : la suite du jeu attend qu'elles soient faites.";

    /// <summary>The worker stopped to let something the user asked go first; it starts again once that is done.</summary>
    private volatile bool _yielded;

    private LadderWorker()
    {
        ComfyUi.Instance.TurnChanged += () =>
        {
            if (_yielded && !ComfyUi.Instance.UserWaiting && !ComfyUi.Instance.Busy)
            {
                _yielded = false;
                Kick();
            }
        };
    }

    public bool Running => Volatile.Read(ref _running) != 0;

    private void Say(string status)
    {
        Status = status;
        Changed?.Invoke();
    }

    /// <summary>« La conquête » is on screen: its pictures are made before the 15-floor game's (else after).</summary>
    public volatile bool ConquestFirst;

    /// <summary>The same for the chess.</summary>
    public volatile bool ChessFirst;

    /// <summary>One piece of work, of either game; false when there is nothing to do (or it cannot be done now).</summary>
    private async Task<bool> StepAsync()
    {
        if (ConquestFirst && await ConquestAsync()) return true;
        if (ChessFirst && await ChessAsync()) return true;
        if (AuctionFirst && await AuctionAsync()) return true;
        if (DateTime.UtcNow < _pauseUntil) return false;
        if (await ClimbAsync()) return true;
        if (!ConquestFirst && DateTime.UtcNow >= _pauseUntil && await ConquestAsync()) return true;
        if (!ChessFirst && DateTime.UtcNow >= _pauseUntil && await ChessAsync()) return true;
        return !AuctionFirst && DateTime.UtcNow >= _pauseUntil && await AuctionAsync();
    }

    /// <summary>Whether the pictures can be made now; says why not.</summary>
    private bool CanWork()
    {
        if (ComfyUi.Instance.UserWaiting)
        {
            _yielded = true;
            return false;
        }
        if (ComfyUi.Instance.Missing() is { } missing) { Error = "Rien ne peut être préparé sur ce PC : " + missing; Changed?.Invoke(); return false; }
        if (StyleTrainer.Busy) { Say("La carte graphique est occupée : la suite attend."); return false; }
        return true;
    }

    // The conquest being played: its sentences, then the picture of the board played and of the one after it.
    private async Task<bool> ConquestAsync()
    {
        var repo = new LadderRepository(new SqliteConnectionFactory());
        if (repo.CurrentConquest() is not { } game || ConquestRun.FromJson(game.State) is not { IsOver: false } run) return false;
        var board = run.NextPicture(repo.Shots(game.Id, 0).Select(s => s.Stage).ToHashSet());
        return board != 0 && await PictureOfAsync(repo, game, run.Twist, ConquestRun.Stage(board), "des tableaux de la conquête", $"du tableau {board}");
    }

    // The chess series being played: the same, the level played first; then the pictures won before they were made.
    private async Task<bool> ChessAsync()
    {
        var repo = new LadderRepository(new SqliteConnectionFactory());
        return ChessLedger.NextPicture(repo) is { } next
               && await PictureOfAsync(repo, next.Game, next.Run.Twist, ChessRun.Stage(next.Level), "des images de la série", $"du niveau {next.Level}");
    }

    // One picture of a game beside the 15 floors, taking a floor's sentence and richness; the sentences first when missing.
    private async Task<bool> PictureOfAsync(LadderRepository repo, LadderGame game, int twist, int stage, string all, string one)
    {
        if (!CanWork()) return false;
        try
        {
            var stages = repo.Stages(game.Id, 0);
            if (stages.Count < LadderMath.Stages)
            {
                Say($"Écriture {all}…");
                await WriteStagesAsync(repo, game, twist, 0);
                return Done();
            }
            Say($"Image {one} en préparation…");
            var watch = Stopwatch.StartNew();
            var made = await DrawAsync(repo, game, 0, stages.First(s => s.Position == stage).Picture, twist, stage);
            LastTook["image"] = watch.Elapsed;
            try
            {
                var jpeg = await Task.Run(() => SlotCompute.Jpeg(made));
                repo.AddShot(game.Id, 0, stage, LadderRepository.StorePicture(jpeg));
                CryptographicOperations.ZeroMemory(jpeg);
            }
            finally { CryptographicOperations.ZeroMemory(made); }
            return Done();
        }
        catch (Exception ex) { return Failed(ex); }
    }

    private bool Failed(Exception ex)
    {
        Error = "La préparation s'est arrêtée : " + ex.Message;
        _pauseUntil = DateTime.UtcNow + PauseAfterError;
        Changed?.Invoke();
        return false;
    }

    // The 15 sentences of a game. A story (first this, then that…) gets its steps spread over the 15 floors; anything
    // else, the usual stages.
    private async Task WriteStagesAsync(LadderRepository repo, LadderGame game, int twist, int round)
    {
        var subject = game.Subject;
        if (LadderCriteria.People(subject).Count == 0) subject = LadderPrompts.WithNamed(subject, await ComfyUi.Instance.AskAsync(LadderPrompts.NamesQuestion(subject), LadderPrompts.NamesLength));
        var story = await TimedAsync("histoire", () => AskAsync(LadderPrompts.StoryQuestion(game.Subject), a => LadderPrompts.ParseStory(a, round), LadderPrompts.RunAnswerLength))
                    ?? throw new InvalidOperationException("l'histoire reçue était illisible, nouvel essai dans une minute.");
        var question = story.Steps.Count >= 2 ? LadderPrompts.StoryStagesQuestion(subject, story) : LadderPrompts.RunStagesQuestion(subject, twist);
        var parsed = await TimedAsync("étapes", () => AskAsync(question, a => LadderPrompts.ParseRunStages(a, twist, round, subject), LadderPrompts.RunAnswerLength))
                     ?? throw new InvalidOperationException("les étages reçus étaient illisibles, nouvel essai dans une minute.");
        repo.AddRunStages(game.Id, round, parsed);
    }

    private async Task<bool> ClimbAsync()
    {
        var repo = new LadderRepository(new SqliteConnectionFactory());
        var game = repo.Current();
        if (game is null || RogueRun.FromJson(game.State) is not { } run) return false; // an older game: nothing more to make
        // A run given up (or ended): nothing more to prepare until the next one starts (it kicks the worker again).
        if (run.Over) return false;
        if (!CanWork()) return false;
        try
        {
            var round = run.RunIndex;
            var stages = repo.Stages(game.Id, round);
            if (stages.Count < LadderMath.Stages)
            {
                Say("Écriture des 15 étages de la run…");
                await WriteStagesAsync(repo, game, run.Twist, round);
                return Done();
            }

            var tools = repo.Tools(game.Id);
            var tiers = LadderRepository.ToolCount(tools) / LadderMath.TierSize;
            if (tiers < RoguePlan.TiersWanted(run))
            {
                Say(tiers == 0 ? "Écriture des premiers alliés…" : "Écriture d'une nouvelle série d'alliés…");
                var wantCurrency = game.Currency.Length == 0;
                var earlier = tools.OrderBy(t => t.Index).Select(t => t.Name).ToList();
                var parsed = await TimedAsync("outils", () => AskAsync(LadderPrompts.ToolsQuestion(game.ToolTheme, tiers, earlier, wantCurrency), LadderPrompts.ParseTools))
                             ?? throw new InvalidOperationException("les alliés reçus étaient illisibles, nouvel essai dans une minute.");
                repo.AddTier(game.Id, tiers, parsed.Tools);
                if (wantCurrency && parsed.Currency.Length > 0) repo.SetCurrency(game.Id, parsed.Currency);
                return Done();
            }

            var shots = repo.Shots(game.Id, round);
            switch (RoguePlan.Next(run, shots.Select(s => (s.Stage, s.Zones.Length > 0)).ToList(), tools.Any(t => t.IconPath.Length == 0)))
            {
                case { Kind: RoguePlan.Enemy } w: return await EnemyAsync(repo, game, run, stages, w.Floor, w.Index);
                case { Kind: RoguePlan.Stage } w: return await PictureAsync(repo, game, run, w.Floor, stages, shots);
                case { Kind: RoguePlan.Zones } w: return await ZonesOfAsync(repo, run, shots.First(s => s.Stage == w.Stage));
                case { Kind: RoguePlan.Icon }: return await IconAsync(repo, game, tools.First(t => t.IconPath.Length == 0));
            }
            Error = null;
            return false;
        }
        catch (Exception ex) { return Failed(ex); }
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
    private static async Task<T?> AskAsync<T>(string question, Func<string, T?> parse, int length = LadderPrompts.AnswerLength) where T : class
    {
        var first = await ComfyUi.Instance.AskAsync(question, length);
        if (parse(first) is { } ok) return ok;
        var again = await ComfyUi.Instance.AskAsync(question + "\nReply with one valid JSON object only, nothing before or after it.", length);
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

    // A stage picture (PNG) of any of the games. When its people must keep their faces (LadderPrompts.KeptPeople), it is made
    // from the game's portrait, itself made here the first time.
    private async Task<byte[]> DrawAsync(LadderRepository repo, LadderGame game, int round, string picture, int twist, int stage)
    {
        const int side = LadderPrompts.PictureSide;
        string Styled(string p) => Named(p, LadderCriteria.Named(game.Subject));
        var prompt = LadderPrompts.RunPicturePrompt(picture, twist, stage);
        var people = LadderPrompts.KeptPeople(game.Subject, picture);
        if (people.Length == 0) return (await ComfyUi.Instance.GenerateAsync(Styled(prompt), side, side, 1, null))[0];

        byte[]? portrait = null;
        try
        {
            if (repo.Shots(game.Id).FirstOrDefault(s => s.Stage == LadderPrompts.PortraitStage) is { } stored)
            {
                // Missing or out of reach (the phone's, not here yet): this picture is made without it, not the whole game stopped.
                try { portrait = await Task.Run(() => MediaStorage.ReadAllBytes(MediaStorage.ResolveFullPath(stored.ImagePath))); }
                catch (System.IO.IOException) { return (await ComfyUi.Instance.GenerateAsync(Styled(prompt), side, side, 1, null))[0]; }
            }
            else
            {
                var made = await ComfyUi.Instance.GenerateAsync(Styled(LadderPrompts.PortraitPrompt(people, picture)), side, side, 1, null);
                portrait = made[0];
                var jpeg = await Task.Run(() => SlotCompute.Jpeg(portrait));
                repo.AddShot(game.Id, round, LadderPrompts.PortraitStage, LadderRepository.StorePicture(jpeg));
                CryptographicOperations.ZeroMemory(jpeg);
            }
            var drawn = await ComfyUi.Instance.RunAsync(
                new ComfyUi.EditInput("edit", portrait, Styled(LadderPrompts.FromPortrait(people, prompt)), null, null, false, 1, "qwen", null, KeepColors: true), null);
            return drawn[0];
        }
        finally { if (portrait is not null) CryptographicOperations.ZeroMemory(portrait); }
    }

    // A stage picture: generated from its own sentence, every stage (an edit of the one before kept the same pose).
    // Its weak points are found at once, from the picture in memory.
    private async Task<bool> PictureAsync(LadderRepository repo, LadderGame game, RogueRun run, int stage, List<LadderStage> stages, List<LadderShot> shots)
    {
        Say($"Image de l'étage {stage} en préparation…");
        var target = stages.First(s => s.Position == stage);
        byte[] png;
        var watch = Stopwatch.StartNew();
        // Each stage is generated fresh with its own framing: an edit of the stage before kept the same pose and could
        // come back almost unchanged (the same reward twice).
        png = await DrawAsync(repo, game, run.RunIndex, target.Picture, run.RunIndex, stage);
        LastTook["image"] = watch.Elapsed;
        return await StoreAsync(repo, game, run, stage, png, LadderPrompts.PictureSide);
    }

    // An enemy of a floor: a small picture from its bestiary look, with its weak points. Nothing of the player's subject
    // (nor its styles) goes into it.
    private async Task<bool> EnemyAsync(LadderRepository repo, LadderGame game, RogueRun run, List<LadderStage> stages, int floor, int index)
    {
        var (name, look) = LadderPrompts.Enemies(stages.First(s => s.Position == floor).Enemies)[index];
        Say($"Ennemi « {name} » en préparation…");
        var watch = Stopwatch.StartNew();
        var made = await ComfyUi.Instance.GenerateAsync(LadderPrompts.EnemyPrompt(look), LadderPrompts.EnemySide, LadderPrompts.EnemySide, 1, null);
        LastTook["ennemi"] = watch.Elapsed;
        return await StoreAsync(repo, game, run, LadderPrompts.EnemyStage(floor, index), made[0], LadderPrompts.EnemySide);
    }

    private async Task<bool> StoreAsync(LadderRepository repo, LadderGame game, RogueRun run, int stage, byte[] png, int side)
    {
        try
        {
            var zones = await ZonesAsync(png, run.Hint);
            var jpeg = await Task.Run(() => SlotCompute.Jpeg(png));
            repo.AddShot(game.Id, run.RunIndex, stage, LadderRepository.StorePicture(jpeg));
            CryptographicOperations.ZeroMemory(jpeg);
            if (repo.Shots(game.Id, run.RunIndex).FirstOrDefault(s => s.Stage == stage) is { } shot) repo.SetZones(shot.Id, zones);
            return Done();
        }
        finally { CryptographicOperations.ZeroMemory(png); }
    }

    // Weak points of a picture already stored without them (made by another device, or before a failure).
    private async Task<bool> ZonesOfAsync(LadderRepository repo, RogueRun run, LadderShot shot)
    {
        Say("Recherche des points faibles…");
        var picture = await Task.Run(() => MediaStorage.ReadAllBytes(shot.ImagePath));
        try { repo.SetZones(shot.Id, await ZonesAsync(picture, run.Hint)); }
        finally { CryptographicOperations.ZeroMemory(picture); }
        return Done();
    }

    /// <summary>The pink zones of a picture: asked with the game's « Points faibles » when given (the AI's own pick added
    /// while fewer than 2), cleaned (LadderPrompts.CleanZones).</summary>
    internal static async Task<string> ZonesAsync(byte[] picture, string hint)
    {
        var watch = Stopwatch.StartNew();
        var first = LadderPrompts.ParseBoxes(await ComfyUi.Instance.SeeAsync(picture, LadderPrompts.WeakSpotQuestion(hint), 400));
        List<(double, double, double, double)>? more = null;
        if (first.Count < 2 && hint.Trim().Length > 0)
            more = LadderPrompts.ParseBoxes(await ComfyUi.Instance.SeeAsync(picture, LadderPrompts.WeakSpotQuestion(null), 400));
        Instance.LastTook["points faibles"] = watch.Elapsed;
        return LadderPrompts.CleanZones(first, more);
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
