using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using AkashicRecords.App.Views;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Sync;
using SkiaSharp;

namespace AkashicRecords.App.Sync;

/// <summary>
/// The AI edits of shared computing ("edit" and "restore" jobs of the hub, model FLUX Kontext), run on this computer
/// through a local ComfyUI (portable install, chosen in the computing window). ComfyUI is started hidden when a job
/// comes and stopped after a while without work, so its memory is given back. Nothing stays in its folders: the files
/// a job puts there are deleted once the result is on the hub, where every device sees it.
///
/// The three recipes (validated by hand on real photos before being written here):
///  - edit, no mask: Kontext redraws the whole picture following the sentence (about 1 megapixel), then a large
///    original gets its size back with Nomos ×4;
///  - edit with a mask (painted and/or found from a text by SAM 3.1): the zone, zoomed to about 1 megapixel in its
///    own shape, is redrawn there only and pasted back, so the rest of the picture stays identical; with "erase" the
///    zone is grown to take the object's outline in (RealVisXL also has LaMa empty it first);
///  - restore: Kontext cleans the picture up (blur, noise, compression), then Nomos ×4.
/// </summary>
public sealed class ComfyUi
{
    public static ComfyUi Instance { get; } = new();

    /// <summary>The model name the hub gives these jobs (its ComputeCatalog.Kontext).</summary>
    public const string Model = "flux-kontext";

    private const string Url = "http://127.0.0.1:8188";
    private static readonly TimeSpan StopAfter = TimeSpan.FromMinutes(10);

    public const string RestorePrompt = "Restore this photo in high definition: sharp, highly detailed, remove blur, noise and compression artifacts. " +
                                        "Keep the content, the people, the framing and the colors exactly the same.";

    // What the recipes need inside the ComfyUI folder.
    private static readonly string[] Required =
    [
        @"ComfyUI\models\diffusion_models\flux1-dev-kontext_fp8_scaled.safetensors",
        @"ComfyUI\models\text_encoders\clip_l.safetensors",
        @"ComfyUI\models\text_encoders\t5xxl_fp8_e4m3fn_scaled.safetensors",
        @"ComfyUI\models\vae\ae.safetensors",
        @"ComfyUI\models\upscale_models\4xNomosWebPhoto_RealPLKSR.safetensors",
        @"ComfyUI\models\inpaint\big-lama.pt",
        @"ComfyUI\models\checkpoints\sam3.1_multiplex_fp16.safetensors",
        @"ComfyUI\custom_nodes\ComfyUI-Inpaint-CropAndStitch",
        @"ComfyUI\custom_nodes\comfyui-inpaint-nodes",
    ];

    private readonly HttpClient _http = new() { BaseAddress = new Uri(Url), Timeout = TimeSpan.FromMinutes(2) };
    private readonly SemaphoreSlim _gate = new(1, 1);

    // ---- turns: one piece of work at a time on the graphics card; the user's own before the game's background work

    /// <summary>True in the flow of background work (the profile game preparing ahead, LadderWorker): such work steps
    /// aside while one of the user's own waits (<see cref="UserWaiting"/>).</summary>
    public static readonly AsyncLocal<bool> Background = new();

    private int _userWaiting;
    private volatile bool _heldByBackground;

    /// <summary>Something the user asked (a picture to make, an edit…) is waiting for its turn.</summary>
    public bool UserWaiting => Volatile.Read(ref _userWaiting) > 0;

    /// <summary>Some piece of work has the card right now.</summary>
    public bool Busy => _gate.CurrentCount == 0;

    /// <summary>The card is busy with background work (the game's) right now.</summary>
    public bool HeldByBackground => _heldByBackground && _gate.CurrentCount == 0;

    /// <summary>A turn began or ended (raised on a worker thread): the game and the waiting windows update their line.</summary>
    public event Action? TurnChanged;

    private async Task EnterAsync()
    {
        var background = Background.Value;
        if (!background)
        {
            Interlocked.Increment(ref _userWaiting);
            TurnChanged?.Invoke();
        }
        try { await _gate.WaitAsync(); }
        finally { if (!background) Interlocked.Decrement(ref _userWaiting); }
        _heldByBackground = background;
        TurnChanged?.Invoke();
    }

    private void Leave()
    {
        _heldByBackground = false;
        _gate.Release();
        TurnChanged?.Invoke();
    }
    private Process? _process; // the ComfyUI this app started (one already running is used, never stopped)
    private DateTime _lastUse = DateTime.MinValue;
    private Timer? _idleTimer;

    /// <summary>The portable ComfyUI folder (the one holding python_embeded and ComfyUI), or null when none is set.</summary>
    public string? Dir => ComputeService.Instance.ComfyUiDir;

    /// <summary>Why AI edits cannot run on this computer, or null when they can.</summary>
    public string? Missing()
    {
        var dir = Dir;
        if (string.IsNullOrWhiteSpace(dir)) return "Dossier ComfyUI non choisi.";
        if (!File.Exists(Path.Combine(dir, @"python_embeded\python.exe")) || !File.Exists(Path.Combine(dir, @"ComfyUI\main.py")))
            return "Ce dossier n'est pas un ComfyUI portable (python_embeded et ComfyUI attendus).";
        var absent = Required.FirstOrDefault(r => !File.Exists(Path.Combine(dir, r)) && !Directory.Exists(Path.Combine(dir, r)));
        return absent is null ? null : "Il manque dans ComfyUI : " + absent;
    }

    public bool Available => Missing() is null;

    /// <summary>
    /// One edit, from memory: the picture's bytes (any format the app reads), "edit" (a sentence, optionally a mask PNG —
    /// white where the change goes — and words naming the zone, erase or not, the engine) or "restore"; `Hide` = white
    /// where the picture is hidden from the AI. `Tries` versions are drawn. Each version of an edit goes through
    /// <see cref="EditColorFix"/> (the picture's own pixels back where nothing changed, the AI's colour cast removed) unless `KeepColors`.
    /// </summary>
    public sealed record EditInput(string Kind, byte[] Picture, string? Prompt, byte[]? Mask, string? MaskText, bool Erase, int Tries, string Engine, byte[]? Hide,
        bool KeepColors = false, IReadOnlyList<GivenStyle>? Styles = null);

    /// <summary>Does one job of the hub: returns the paths of its versions (PNG, one per try) in `work`.</summary>
    public async Task<List<string>> RunAsync(HubClient hub, HubComputeJob job, string work)
    {
        var (prompt, maskHash, maskText, erase, tries, engine, hideHash, keepColors) = ReadParams(job);
        async Task<byte[]> Fetch(string hash, string file, string missing)
        {
            var path = Path.Combine(work, file);
            if (!await hub.DownloadFileAsync(hash, path)) throw new InvalidOperationException(missing);
            return await File.ReadAllBytesAsync(path);
        }
        var picture = await Fetch(job.InputHash, "input" + Path.GetExtension(job.InputName).ToLowerInvariant(), "L'image n'est plus sur le serveur.");
        var mask = maskHash is null ? null : await Fetch(maskHash, "mask.png", "Le masque n'est plus sur le serveur.");
        var hide = hideHash is null ? null : await Fetch(hideHash, "hide.png", "Le cache n'est plus sur le serveur.");
        var versions = await RunAsync(new EditInput(job.Kind ?? "edit", picture, prompt, mask, maskText, erase, tries, engine, hide, keepColors), job.Id);
        var paths = new List<string>();
        for (var i = 0; i < versions.Count; i++)
        {
            var path = Path.Combine(work, $"result-{i + 1}.png");
            await File.WriteAllBytesAsync(path, versions[i]);
            paths.Add(path);
        }
        return paths;
    }

    /// <summary>
    /// Does one edit and returns its versions (PNG bytes, one per try). `jobId` names the files of a hub job in
    /// ComfyUI's folders (deleted afterwards). Without it (a profile slot), nothing is left behind: the upload gets a
    /// random name and is deleted once the work is done, the result comes back over ComfyUI's websocket
    /// (SaveImageWebsocket) or, without that node, as a preview read then deleted at once, the prompt is taken out of
    /// ComfyUI's history, and a ComfyUI started for it writes no log.
    /// </summary>
    public async Task<List<byte[]>> RunAsync(EditInput input, string? jobId)
    {
        var leaveNothing = jobId is null;
        await EnterAsync();
        var uploaded = new List<string>();
        var produced = new List<string>();
        var prompts = new List<string>();
        try
        {
            var (prompt, maskText, erase, tries, engine) = (input.Prompt, input.MaskText, input.Erase, Math.Clamp(input.Tries, 1, 4), input.Engine);
            if (input.Kind == "restore") (prompt, maskText, erase, engine) = (RestorePrompt, null, false, "kontext");
            else if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("Demande de modification sans phrase.");
            if (engine == "sdxl" && !File.Exists(Path.Combine(Dir!, RealVisXlFile)))
                throw new InvalidOperationException("RealVisXL n'est pas dans ce ComfyUI (" + RealVisXlFile + ").");
            if (engine == "qwen" && QwenFiles.FirstOrDefault(f => !File.Exists(Path.Combine(Dir!, f))) is { } absentQwen)
                throw new InvalidOperationException("Qwen Image 2.1 n'est pas dans ce ComfyUI (" + absentQwen + ").");
            // Styles (profile slot, Qwen): the sentence goes with the styles' triggers and words, their files are
            // copied decrypted into ComfyUI's loras folder for this run only (deleted in finally, swept at each run).
            // Styles handed with a blind job (StyleCopies) come the same way, the prompt already rewritten.
            SweepStyleFiles();
            if (engine == "qwen" && input.Kind == "edit")
                prompt = await PlaceStylesAsync(prompt, leaveNothing ? input.Styles : null, leaveNothing && AppPaths.InSlot);

            // The picture upright (orientation applied), with the painted zone as transparency: ComfyUI's LoadImage
            // turns transparency into its mask.
            var source = input.Picture;
            var mask = input.Kind == "restore" ? null : input.Mask;
            // Hidden parts (painted with « Cacher à l'IA »): Kontext is only shown the rest — cut to its bounding box,
            // the hidden pixels inside it filled flat grey — and each result is put back into the whole picture with
            // the hidden parts restored exactly as they were.
            byte[]? whole = null;
            var hide = input.Kind == "restore" ? null : input.Hide;
            SKRectI visible = default;
            if (hide is not null)
            {
                whole = source;
                (source, mask, visible) = Conceal(whole, mask, hide);
            }
            var tag = jobId ?? Guid.NewGuid().ToString("N");
            var name = leaveNothing ? tag + ".png" : $"akashic-{tag}.png";
            var (prepared, width, height, zone) = Prepare(source, mask);

            await EnsureRunningAsync(quiet: leaveNothing);
            uploaded.Add(await UploadAsync(prepared, name));
            var output = leaveNothing ? await QuietOutputAsync() : Output.Saved;

            // One run per try, each with its own seed: the versions differ, the user keeps one.
            var results = new List<byte[]>();
            // A removal with Kontext is checked: when the painted zone barely changed, Kontext kept what was to be
            // removed (it does on some draws), and the try is drawn again with another seed, twice at most.
            var check = erase && engine != "sdxl" && mask is not null && input.Kind != "restore";
            for (var t = 0; t < tries; t++)
            {
                byte[] result;
                for (var attempt = 0; ; attempt++)
                {
                    var graph = input.Kind == "restore" ? Restore(name, tag)
                        : engine == "sdxl" ? EditSdxl(name, tag, prompt!, mask is not null, maskText, erase, width, height)
                        : Edit(name, tag, prompt!, mask is not null, maskText, erase, width, height, zone, whole is not null, engine == "qwen");
                    result = await RunGraphAsync(graph, output, produced, prompts);
                    if (!check || attempt == 2 || ZoneChange(source, result, mask!) >= KeptBelow) break;
                }
                if (whole is not null) result = Unconceal(whole, hide!, visible, result);
                if (input.Kind != "restore" && !input.KeepColors) result = Settle(input.Picture, result, input.Mask);
                results.Add(result);
            }
            return results;
        }
        finally
        {
            _lastUse = DateTime.UtcNow;
            _styleFiles.Clear();
            SweepStyleFiles();
            Cleanup(uploaded, produced);
            if (leaveNothing) await ForgetAsync(prompts);
            Leave();
        }
    }

    // The style files of the current run (name in ComfyUI's loras folder, strength), chained by Qwen(); runs are one
    // at a time (_gate), so one list is enough.
    private static readonly List<(string File, double Strength)> _styleFiles = new();
    private const string StyleFilePrefix = "~t";

    private string StyleFolder => Path.Combine(Dir!, @"ComfyUI\models\loras");

    // Copies a stored style file, decrypted, into ComfyUI's loras folder under a random name; returns that name.
    private Task<string> PlaceStyleFileAsync(string storedPath) => PlaceStyleFileAsync(async target =>
    {
        await using var source = MediaStorage.OpenRead(storedPath);
        await source.CopyToAsync(target, 1 << 20);
    });

    // The same for a style handed with a job (GivenStyle): `write` puts the file's bytes into the target stream.
    private async Task<string> PlaceStyleFileAsync(Func<Stream, Task> write)
    {
        Directory.CreateDirectory(StyleFolder);
        var name = $"{StyleFilePrefix}{Guid.NewGuid():N}.safetensors";
        await using var target = new FileStream(Path.Combine(StyleFolder, name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await write(target);
        return name;
    }

    /// <summary>
    /// A style handed with a job instead of read from the open data root (the blind work, StyleCopies): `WriteTo`
    /// writes the style file's bytes into the stream it is given; the job's prompt already carries the style's words.
    /// </summary>
    public sealed record GivenStyle(Func<Stream, Task> WriteTo, double Strength);

    // The run's style files: the ones handed with the job, else (in a profile slot, Qwen) the ones the prompt calls,
    // the prompt then rewritten. Returns the prompt to use.
    private async Task<string?> PlaceStylesAsync(string? prompt, IReadOnlyList<GivenStyle>? given, bool fromSlot)
    {
        if (given is not null) // a blind job: never the styles of a data root open here
        {
            foreach (var s in given) _styleFiles.Add((await PlaceStyleFileAsync(s.WriteTo), s.Strength));
            return prompt;
        }
        if (!fromSlot) return prompt;
        var called = StyleMatch.Called(prompt, new StyleRepository(new SqliteConnectionFactory()).GetAll());
        if (called.Count == 0) return prompt;
        foreach (var layer in called.SelectMany(s => s.Layers))
            _styleFiles.Add((await PlaceStyleFileAsync(layer.Path), layer.Strength));
        return StyleMatch.Rewrite(prompt!, called);
    }

    // Deletes every style copy left in ComfyUI's loras folder (after a run, and before one in case a run was cut).
    private void SweepStyleFiles()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(Dir) || !Directory.Exists(StyleFolder)) return;
            // Its copies, and what an older wipe left under a random name (16 hex characters, no extension).
            foreach (var f in Directory.EnumerateFiles(StyleFolder))
            {
                var n = Path.GetFileName(f);
                if ((n.StartsWith(StyleFilePrefix) && n.EndsWith(".safetensors"))
                    || System.Text.RegularExpressions.Regex.IsMatch(n, "^[0-9a-f]{16}$"))
                    AkashicRecords.Infrastructure.Storage.Wipe.File(f);
            }
        }
        catch (IOException) { }
    }

    // Deletes the pictures profile work uploaded into ComfyUI's input folder (random 32-hex names) that a cut run left
    // there: the app killed mid-job, the profile locked during a run. Hub jobs upload as "akashic-…" and are not touched.
    private void SweepInputFiles()
    {
        try
        {
            var dir = Dir;
            if (string.IsNullOrWhiteSpace(dir)) return;
            var input = Path.Combine(dir, @"ComfyUI\input");
            if (!Directory.Exists(input)) return;
            foreach (var f in Directory.EnumerateFiles(input))
                if (IsSlotUpload(Path.GetFileName(f)))
                    AkashicRecords.Infrastructure.Storage.Wipe.File(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A name profile work gives its uploads: 32 lowercase hex characters, ".png".</summary>
    internal static bool IsSlotUpload(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9a-f]{32}\.png\z");

    /// <summary>
    /// Style training (profile slot): Qwen3-VL (the text encoder of Qwen Image, already here) answers `question` about
    /// the picture, and MediaPipe finds the face (white where it is, all black when none). Leaves nothing behind, like
    /// a slot edit: random upload name deleted after, result over the websocket, prompt taken out of the history.
    /// </summary>
    public async Task<(string Answer, byte[] FaceMask)> LookAsync(byte[] png, string question)
    {
        await EnterAsync();
        var uploaded = new List<string>();
        var produced = new List<string>();
        var prompts = new List<string>();
        try
        {
            if (QwenFiles.FirstOrDefault(f => !File.Exists(Path.Combine(Dir!, f))) is { } absent)
                throw new InvalidOperationException("Qwen Image 2.1 n'est pas dans ce ComfyUI (" + absent + ").");
            await EnsureRunningAsync(quiet: true);
            uploaded.Add(await UploadAsync(png, Guid.NewGuid().ToString("N") + ".png"));
            var output = await QuietOutputAsync();
            var g = new JsonObject
            {
                ["1"] = Node("LoadImage", new { image = uploaded[0] }),
                ["2"] = Node("CLIPLoader", new { clip_name = "qwen3vl_8b_int8_convrot.safetensors", type = "qwen_image", device = "default" }),
                ["5"] = Node("LoadMediaPipeFaceLandmarker", new { model_name = "mediapipe_face_fp32.safetensors" }),
                ["6"] = Node("MediaPipeFaceLandmarker", new { face_detection_model = Out("5", 0), image = Out("1", 0), detector_variant = "both", num_faces = 0, min_confidence = 0.4, missing_frame_fallback = "empty" }),
                ["7"] = Node("MediaPipeFaceMask", new { face_landmarks = Out("6", 0), regions = "all" }),
                ["8"] = Node("MaskToImage", new { mask = Out("7", 0) }),
                ["99"] = Node("SaveImage", new { images = Out("8", 0), filename_prefix = "m" }),
            };
            var ask = Node("TextGenerateV2", new { clip = Out("2", 0), prompt = question, max_length = 300, sampling_mode = "off" });
            ((JsonObject)ask["inputs"]!)["images.image1"] = Out("1", 0);
            g["3"] = ask;
            g["4"] = Node("PreviewAny", new { source = Out("3", 0) });
            var mask = await RunGraphAsync(g, output, produced, prompts);
            return (await TextOfAsync(prompts[^1], "4"), mask);
        }
        finally
        {
            _lastUse = DateTime.UtcNow;
            Cleanup(uploaded, produced);
            await ForgetAsync(prompts);
            Leave();
        }
    }

    /// <summary>
    /// A text answer from Qwen3-VL (the text encoder of Qwen Image, used as a language model), no picture: `prompt`
    /// in, the generated text out, greedy. Leaves nothing behind (no upload, prompt taken out of the history, no log
    /// when ComfyUI is started for it).
    /// </summary>
    public async Task<string> AskAsync(string prompt, int maxLength)
    {
        await EnterAsync();
        var prompts = new List<string>();
        try
        {
            if (QwenFiles.FirstOrDefault(f => !File.Exists(Path.Combine(Dir!, f))) is { } absent)
                throw new InvalidOperationException("Qwen Image 2.1 n'est pas dans ce ComfyUI (" + absent + ").");
            await EnsureRunningAsync(quiet: true);
            var g = new JsonObject
            {
                ["2"] = Node("CLIPLoader", new { clip_name = "qwen3vl_8b_int8_convrot.safetensors", type = "qwen_image", device = "default" }),
                ["3"] = Node("TextGenerateV2", new { clip = Out("2", 0), prompt, max_length = Math.Clamp(maxLength, 16, 4096), sampling_mode = "off" }),
                ["4"] = Node("PreviewAny", new { source = Out("3", 0) }),
            };
            var id = await QueueAsync(g, null);
            prompts.Add(id);
            return await TextWhenDoneAsync(id, "4");
        }
        finally
        {
            _lastUse = DateTime.UtcNow;
            await ForgetAsync(prompts);
            Leave();
        }
    }

    /// <summary>
    /// A text answer from Qwen3-VL about a picture (`png`), greedy, nothing else (no face mask). Leaves nothing behind:
    /// random upload name deleted after, prompt taken out of the history.
    /// </summary>
    public Task<string> SeeAsync(byte[] png, string question, int maxLength) => SeeAllAsync([png], question, maxLength);

    /// <summary>
    /// The same about several pictures read together, in order (« Lire des captures »: a recipe or words over several
    /// screenshots; at most 50, the node's limit). Leaves nothing behind either.
    /// </summary>
    public async Task<string> SeeAllAsync(IReadOnlyList<byte[]> pictures, string question, int maxLength)
    {
        if (pictures.Count is 0 or > 50) throw new ArgumentException("Entre 1 et 50 images.", nameof(pictures));
        await EnterAsync();
        var uploaded = new List<string>();
        var prompts = new List<string>();
        try
        {
            if (QwenFiles.FirstOrDefault(f => !File.Exists(Path.Combine(Dir!, f))) is { } absent)
                throw new InvalidOperationException("Qwen Image 2.1 n'est pas dans ce ComfyUI (" + absent + ").");
            await EnsureRunningAsync(quiet: true);
            foreach (var png in pictures) uploaded.Add(await UploadAsync(png, Guid.NewGuid().ToString("N") + ".png"));
            var ask = Node("TextGenerateV2", new { clip = Out("2", 0), prompt = question, max_length = Math.Clamp(maxLength, 16, 4096), sampling_mode = "off" });
            var g = new JsonObject
            {
                ["2"] = Node("CLIPLoader", new { clip_name = "qwen3vl_8b_int8_convrot.safetensors", type = "qwen_image", device = "default" }),
                ["3"] = ask,
                ["4"] = Node("PreviewAny", new { source = Out("3", 0) }),
            };
            for (var i = 0; i < uploaded.Count; i++)
            {
                g[(100 + i).ToString()] = Node("LoadImage", new { image = uploaded[i] });
                ((JsonObject)ask["inputs"]!)["images.image" + (i + 1)] = Out((100 + i).ToString(), 0);
            }
            var id = await QueueAsync(g, null);
            prompts.Add(id);
            return await TextWhenDoneAsync(id, "4");
        }
        finally
        {
            _lastUse = DateTime.UtcNow;
            Cleanup(uploaded, new List<string>());
            await ForgetAsync(prompts);
            Leave();
        }
    }

    // Waits (20 min at most) for a queued prompt, then the text its node `node` (PreviewAny) showed.
    private async Task<string> TextWhenDoneAsync(string id, string node)
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < TimeSpan.FromMinutes(20))
        {
            await Task.Delay(1500);
            using var doc = JsonDocument.Parse(await _http.GetStringAsync("/history/" + id));
            if (!doc.RootElement.TryGetProperty(id, out var entry)) continue;
            if (entry.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Object
                && s.TryGetProperty("status_str", out var st) && st.GetString() == "error")
                throw new InvalidOperationException("ComfyUI a échoué : " + Failure(s));
            if (entry.TryGetProperty("status", out var s2) && s2.ValueKind == JsonValueKind.Object
                && s2.TryGetProperty("completed", out var done) && done.ValueKind == JsonValueKind.True)
                return await TextOfAsync(id, node);
        }
        throw new InvalidOperationException("ComfyUI n'a pas fini en 20 minutes.");
    }

    /// <summary>
    /// A picture made from a sentence alone (profile slot): Qwen Image 2.1 Turbo at `width` x `height` (multiples of
    /// 32, about 1 megapixel), the styles the sentence calls loaded as in an edit (or `styles`, handed with a blind job). `tries` versions, PNG bytes. Leaves
    /// nothing behind (no upload, result over the websocket, prompt out of the history, style copies deleted).
    /// </summary>
    public async Task<List<byte[]>> GenerateAsync(string prompt, int width, int height, int tries, IReadOnlyList<GivenStyle>? styles = null)
    {
        await EnterAsync();
        var produced = new List<string>();
        var prompts = new List<string>();
        try
        {
            if (QwenFiles.FirstOrDefault(f => !File.Exists(Path.Combine(Dir!, f))) is { } absent)
                throw new InvalidOperationException("Qwen Image 2.1 n'est pas dans ce ComfyUI (" + absent + ").");
            SweepStyleFiles();
            prompt = await PlaceStylesAsync(prompt, styles, AppPaths.InSlot) ?? prompt;
            await EnsureRunningAsync(quiet: true);
            var output = await QuietOutputAsync();
            var results = new List<byte[]>();
            for (var t = 0; t < Math.Clamp(tries, 1, 4); t++)
            {
                var g = new JsonObject
                {
                    ["30"] = Node("UNETLoader", new { unet_name = "qwen_image_2.1_turbo_int8_convrot.safetensors", weight_dtype = "default" }),
                    ["31"] = Node("CLIPLoader", new { clip_name = "qwen3vl_8b_int8_convrot.safetensors", type = "qwen_image", device = "default" }),
                    ["32"] = Node("VAELoader", new { vae_name = "qwen_image_2.1_vae_bf16.safetensors" }),
                };
                var model = Out("30", 0);
                for (var i = 0; i < _styleFiles.Count; i++)
                {
                    g[$"7{i}"] = Node("LoraLoaderModelOnly", new { model, lora_name = _styleFiles[i].File, strength_model = _styleFiles[i].Strength });
                    model = Out($"7{i}", 0);
                }
                g["33"] = Node("QwenImage21Cache", new { model, device = "auto", dtype = "default" });
                g["36"] = Node("TextEncodeQwenImage21", new { clip = Out("31", 0), prompt, negative_prompt = "", vae = Out("32", 0), resolution = 1024 });
                // Its empty latent is square: resized to the format (this latent has a 16th of the pixels per side,
                // LatentUpscale counts an 8th: half the size in pixels is asked).
                g["37"] = Node("LatentUpscale", new { samples = Out("36", 2), upscale_method = "nearest-exact", width = width / 2, height = height / 2, crop = "disabled" });
                g["44"] = Node("ManualSigmas", new { sigmas = "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0" });
                g["45"] = Node("KSamplerSelect", new { sampler_name = "euler" });
                g["46"] = Node("RandomNoise", new { noise_seed = Seed() });
                g["47"] = Node("CFGGuider", new { model = Out("33", 0), positive = Out("36", 0), negative = Out("36", 1), cfg = 1.0 });
                g["40"] = Node("SamplerCustomAdvanced", new { noise = Out("46", 0), guider = Out("47", 0), sampler = Out("45", 0), sigmas = Out("44", 0), latent_image = Out("37", 0) });
                g["48"] = Node("VAEDecode", new { samples = Out("40", 0), vae = Out("32", 0) });
                g["41"] = Node("SplitImageWithAlpha", new { image = Out("48", 0) });
                g["99"] = Node("SaveImage", new { images = Out("41", 0), filename_prefix = "g" });
                results.Add(await RunGraphAsync(g, output, produced, prompts));
            }
            return results;
        }
        finally
        {
            _lastUse = DateTime.UtcNow;
            _styleFiles.Clear();
            SweepStyleFiles();
            Cleanup(new List<string>(), produced);
            await ForgetAsync(prompts);
            Leave();
        }
    }

    // The text a node (PreviewAny) showed in a finished prompt.
    private async Task<string> TextOfAsync(string id, string node)
    {
        using var doc = JsonDocument.Parse(await _http.GetStringAsync("/history/" + id));
        if (doc.RootElement.TryGetProperty(id, out var entry) && entry.TryGetProperty("outputs", out var outputs) && outputs.TryGetProperty(node, out var o)
            && o.TryGetProperty("text", out var text))
            return text.ValueKind == JsonValueKind.Array ? string.Join("\n", text.EnumerateArray().Select(t => t.ToString())) : text.ToString();
        return "";
    }

    /// <summary>For a training: ComfyUI's memory back now (waits for a run in progress).</summary>
    public async Task StopForTrainingAsync()
    {
        await EnterAsync();
        try { Stop(); _process = null; } finally { Leave(); }
    }

    private const string RealVisXlFile = @"ComfyUI\models\checkpoints\realvisxl_v5_fp16.safetensors";

    // Qwen-Image 2.1 Turbo (on trial next to Kontext, 2026-11-27): the files of ComfyUI's "Turbo image edit" template.
    private static readonly string[] QwenFiles =
    [
        @"ComfyUI\models\diffusion_models\qwen_image_2.1_turbo_int8_convrot.safetensors",
        @"ComfyUI\models\text_encoders\qwen3vl_8b_int8_convrot.safetensors",
        @"ComfyUI\models\vae\qwen_image_2.1_vae_bf16.safetensors",
    ];

    /// <summary>
    /// Below this mean change of the zone (0-255, on a picture an eighth of the size), a removal kept the object.
    /// Measured on a removed person: kept 1.1, partly removed (hair left) 19, removed 31 to 35.
    /// </summary>
    private const double KeptBelow = 25;

    /// <summary>
    /// The result through <see cref="EditColorFix"/> against the picture it was made from (PNG at the picture's size),
    /// or the result as it was when the step does nothing or fails: a correction never costs the edit.
    /// </summary>
    private static byte[] Settle(byte[] picture, byte[] result, byte[]? maskFile)
    {
        try
        {
            using var before = ImageEditing.DecodeOriented(picture);
            using var after = SKBitmap.Decode(result);
            if (before is null || after is null) return result;
            using var zone = maskFile is null ? null : SKBitmap.Decode(maskFile);
            var (fixedPicture, report) = EditColorFix.Apply(before, after, zone);
            Debug.WriteLine($"EditColorFix: {report}");
            if (fixedPicture is null) return result;
            using (fixedPicture) return Png(fixedPicture);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("EditColorFix failed: " + ex.Message);
            return result;
        }
    }

    /// <summary>How much the painted zone changed between the picture and a result (mean of the brightness difference).</summary>
    private static double ZoneChange(byte[] before, byte[] after, byte[] maskFile)
    {
        using var source = ImageEditing.DecodeOriented(before) ?? throw new InvalidOperationException("Image illisible.");
        var info = new SKImageInfo(Math.Max(1, source.Width / 8), Math.Max(1, source.Height / 8));
        var sampling = new SKSamplingOptions(SKFilterMode.Linear);
        using var a = source.Resize(info, sampling);
        using var resultFull = SKBitmap.Decode(after) ?? throw new InvalidOperationException("Résultat illisible.");
        using var b = resultFull.Resize(info, sampling);
        using var maskFull = SKBitmap.Decode(maskFile) ?? throw new InvalidOperationException("Masque illisible.");
        using var m = maskFull.Resize(info, sampling);
        double total = 0;
        var count = 0;
        static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
        for (var y = 0; y < info.Height; y++)
            for (var x = 0; x < info.Width; x++)
            {
                var z = m.GetPixel(x, y);
                if (Math.Max(z.Red, Math.Max(z.Green, z.Blue)) * z.Alpha / 255 <= 127) continue;
                total += Math.Abs(Luma(a.GetPixel(x, y)) - Luma(b.GetPixel(x, y)));
                count++;
            }
        return count == 0 ? 255 : total / count;
    }

    private static (string? Prompt, string? MaskHash, string? MaskText, bool Erase, int Tries, string Engine, string? HideHash, bool KeepColors) ReadParams(HubComputeJob job)
    {
        using var doc = JsonDocument.Parse(job.Params ?? "{}");
        var r = doc.RootElement;
        var tries = r.TryGetProperty("tries", out var n) && n.ValueKind == JsonValueKind.Number ? Math.Clamp(n.GetInt32(), 1, 4) : 1;
        if (job.Kind == "restore") return (RestorePrompt, null, null, false, tries, "kontext", null, false);
        string? Text(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var prompt = Text("prompt");
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("Demande de modification sans phrase.");
        return (prompt, Text("mask_hash"), Text("mask_text"), r.TryGetProperty("erase", out var e) && e.ValueKind == JsonValueKind.True,
            tries, Text("engine") ?? "kontext", Text("hide_hash"), r.TryGetProperty("keep_colors", out var k) && k.ValueKind == JsonValueKind.True);
    }

    /// <summary>A mask (white = on, any size) at the given size, as 0-255 per pixel.</summary>
    private static byte[] MaskValues(byte[] maskFile, int width, int height)
    {
        using var mask = SKBitmap.Decode(maskFile) ?? throw new InvalidOperationException("Masque illisible.");
        using var scaled = mask.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        var values = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var m = scaled.GetPixel(x, y);
                values[y * width + x] = (byte)(Math.Max(m.Red, Math.Max(m.Green, m.Blue)) * m.Alpha / 255);
            }
        return values;
    }

    /// <summary>
    /// What Kontext is shown when parts are hidden: the bounding box of what is not hidden, the hidden pixels inside it
    /// flat grey (Kontext keeps a flat grey as it is, seen on 4 tries out of 4), and the zone mask cut the same way.
    /// </summary>
    private static (byte[] Source, byte[]? Mask, SKRectI Visible) Conceal(byte[] whole, byte[]? maskFile, byte[] hideFile)
    {
        using var picture = ImageEditing.DecodeOriented(whole) ?? throw new InvalidOperationException("Format d'image illisible sur cet ordinateur.");
        int w = picture.Width, h = picture.Height;
        var hide = MaskValues(hideFile, w, h);
        int left = w, top = h, right = -1, bottom = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (hide[y * w + x] <= 127)
                {
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
        if (right < 0) throw new InvalidOperationException("Toute l'image est cachée : l'IA n'a rien à voir.");
        var rect = new SKRectI(left, top, right + 1, bottom + 1);

        using var part = new SKBitmap(new SKImageInfo(rect.Width, rect.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < rect.Height; y++)
            for (var x = 0; x < rect.Width; x++)
            {
                var c = picture.GetPixel(rect.Left + x, rect.Top + y);
                var a = hide[(rect.Top + y) * w + rect.Left + x] / 255.0;
                part.SetPixel(x, y, new SKColor((byte)(c.Red + (128 - c.Red) * a), (byte)(c.Green + (128 - c.Green) * a), (byte)(c.Blue + (128 - c.Blue) * a)));
            }
        var source = Png(part);

        byte[]? mask = null;
        if (maskFile is not null)
        {
            using var m = SKBitmap.Decode(maskFile) ?? throw new InvalidOperationException("Masque illisible.");
            using var full = m.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear));
            using var cut = new SKBitmap(rect.Width, rect.Height);
            full.ExtractSubset(cut, rect);
            mask = Png(cut);
        }
        return (source, mask, rect);
    }

    /// <summary>
    /// Puts a result drawn on the concealed part back into the whole picture (written over `result`): hidden pixels
    /// get their original back exactly; the original also fades out over a thin band around them, so whatever Kontext
    /// drew against the grey edge does not show. Outside the visible box nothing changes.
    /// </summary>
    private static byte[] Unconceal(byte[] whole, byte[] hideFile, SKRectI visible, byte[] result)
    {
        using var picture = ImageEditing.DecodeOriented(whole) ?? throw new InvalidOperationException("Image illisible.");
        int w = picture.Width, h = picture.Height;
        using var drawn = SKBitmap.Decode(result) ?? throw new InvalidOperationException("Résultat illisible.");
        using var part = drawn.Width == visible.Width && drawn.Height == visible.Height
            ? drawn.Copy()
            : drawn.Resize(new SKImageInfo(visible.Width, visible.Height), new SKSamplingOptions(SKCubicResampler.Mitchell));
        var hide = MaskValues(hideFile, w, h);

        // The hidden zone blurred: how much of the original to keep near it.
        using var hard = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = hide[y * w + x];
                hard.SetPixel(x, y, new SKColor(v, v, v));
            }
        var sigma = Math.Max(2f, Math.Min(visible.Width, visible.Height) * 0.01f);
        using var soft = new SKBitmap(hard.Info);
        using (var canvas = new SKCanvas(soft))
        using (var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) })
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(hard, 0, 0, paint);
        }

        using var output = picture.Copy(SKColorType.Rgba8888);
        for (var y = 0; y < visible.Height; y++)
            for (var x = 0; x < visible.Width; x++)
            {
                int px = visible.Left + x, py = visible.Top + y;
                var keep = Math.Max(hide[py * w + px], (int)soft.GetPixel(px, py).Red) / 255.0;
                var c = part.GetPixel(x, y);
                var o = output.GetPixel(px, py);
                output.SetPixel(px, py, new SKColor((byte)(c.Red + (o.Red - c.Red) * keep), (byte)(c.Green + (o.Green - c.Green) * keep), (byte)(c.Blue + (o.Blue - c.Blue) * keep)));
            }
        return Png(output);
    }

    /// <summary>Writes the upright picture as a PNG, the mask (white = zone, any size) as transparency. Returns its size
    /// and the painted zone's bounding box in its pixels (null without a painted zone).</summary>
    private static (byte[] Png, int Width, int Height, SKRectI? Zone) Prepare(byte[] source, byte[]? maskFile)
    {
        using var picture = ImageEditing.DecodeOriented(source) ?? throw new InvalidOperationException("Format d'image illisible sur cet ordinateur.");
        if (maskFile is not null)
        {
            using var mask = SKBitmap.Decode(maskFile) ?? throw new InvalidOperationException("Masque illisible.");
            using var scaled = mask.Resize(new SKImageInfo(picture.Width, picture.Height), new SKSamplingOptions(SKFilterMode.Linear));
            using var withAlpha = new SKBitmap(new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
            for (var y = 0; y < picture.Height; y++)
                for (var x = 0; x < picture.Width; x++)
                {
                    var c = picture.GetPixel(x, y);
                    var m = scaled.GetPixel(x, y);
                    var zone = Math.Max(m.Red, Math.Max(m.Green, m.Blue)) * m.Alpha / 255;
                    withAlpha.SetPixel(x, y, c.WithAlpha((byte)(255 - zone)));
                    if (zone > 127)
                    {
                        left = Math.Min(left, x); right = Math.Max(right, x);
                        top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                    }
                }
            return (Png(withAlpha), picture.Width, picture.Height, right < 0 ? null : new SKRectI(left, top, right + 1, bottom + 1));
        }
        return (Png(picture), picture.Width, picture.Height, null);
    }

    private static byte[] Png(SKBitmap bitmap)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("Encodage PNG impossible.");
        return data.ToArray();
    }

    // ------------------------------------------------------------------ the recipes (ComfyUI API graphs)

    private static JsonObject Node(string type, object inputs) =>
        new() { ["class_type"] = type, ["inputs"] = JsonSerializer.SerializeToNode(inputs) };

    private static JsonArray Out(string node, int index) => new(node, index);

    private static long Seed() => Random.Shared.NextInt64(1, 1L << 48);

    // The Kontext part, shared: loaders, the sentence, and a sampler fed with `latent` (the reference is `reference`).
    private static void Kontext(JsonObject g, string prompt, JsonArray reference, JsonArray latent)
    {
        g["30"] = Node("UNETLoader", new { unet_name = "flux1-dev-kontext_fp8_scaled.safetensors", weight_dtype = "default" });
        g["31"] = Node("DualCLIPLoader", new { clip_name1 = "clip_l.safetensors", clip_name2 = "t5xxl_fp8_e4m3fn_scaled.safetensors", type = "flux" });
        g["32"] = Node("VAELoader", new { vae_name = "ae.safetensors" });
        g["36"] = Node("CLIPTextEncode", new { text = prompt, clip = Out("31", 0) });
        g["37"] = Node("ReferenceLatent", new { conditioning = Out("36", 0), latent = reference });
        g["38"] = Node("FluxGuidance", new { conditioning = Out("37", 0), guidance = 2.5 });
        g["39"] = Node("ConditioningZeroOut", new { conditioning = Out("36", 0) });
        g["40"] = Node("KSampler", new
        {
            model = Out("30", 0), positive = Out("38", 0), negative = Out("39", 0), latent_image = latent, seed = Seed(),
            steps = 20, cfg = 1.0, sampler_name = "euler", scheduler = "simple", denoise = 1.0,
        });
        g["41"] = Node("VAEDecode", new { samples = Out("40", 0), vae = Out("32", 0) });
    }

    /// <summary>
    /// The Qwen part, in Kontext's place (same node ids for the VAE "32" and the decoded picture "41"): ComfyUI's
    /// "Qwen Image 2.1 Turbo image edit" template without the prompt enhancer — 8 fixed steps, cfg 1. `pixels` is the
    /// reference picture (the model sees it, at its own size rounded to 32); `latent` is what is drawn, or null for a
    /// fresh latent the reference's size.
    /// </summary>
    private static void Qwen(JsonObject g, string prompt, JsonArray pixels, JsonArray? latent)
    {
        g["30"] = Node("UNETLoader", new { unet_name = "qwen_image_2.1_turbo_int8_convrot.safetensors", weight_dtype = "default" });
        g["31"] = Node("CLIPLoader", new { clip_name = "qwen3vl_8b_int8_convrot.safetensors", type = "qwen_image", device = "default" });
        g["32"] = Node("VAELoader", new { vae_name = "qwen_image_2.1_vae_bf16.safetensors" });
        // The run's style files, chained between the model and its cache (node ids 70, 71...).
        var model = Out("30", 0);
        for (var i = 0; i < _styleFiles.Count; i++)
        {
            g[$"7{i}"] = Node("LoraLoaderModelOnly", new { model, lora_name = _styleFiles[i].File, strength_model = _styleFiles[i].Strength });
            model = Out($"7{i}", 0);
        }
        g["33"] = Node("QwenImage21Cache", new { model, device = "auto", dtype = "default" });
        var encode = Node("TextEncodeQwenImage21", new { clip = Out("31", 0), prompt, negative_prompt = "", vae = Out("32", 0), resolution = 0 });
        ((JsonObject)encode["inputs"]!)["images.image_1"] = pixels;
        g["36"] = encode;
        g["44"] = Node("ManualSigmas", new { sigmas = "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0" });
        g["45"] = Node("KSamplerSelect", new { sampler_name = "euler" });
        g["46"] = Node("RandomNoise", new { noise_seed = Seed() });
        g["47"] = Node("CFGGuider", new { model = Out("33", 0), positive = Out("36", 0), negative = Out("36", 1), cfg = 1.0 });
        g["40"] = Node("SamplerCustomAdvanced", new { noise = Out("46", 0), guider = Out("47", 0), sampler = Out("45", 0), sigmas = Out("44", 0), latent_image = latent ?? Out("36", 2) });
        g["48"] = Node("VAEDecode", new { samples = Out("40", 0), vae = Out("32", 0) });
        g["41"] = Node("SplitImageWithAlpha", new { image = Out("48", 0) }); // its VAE has an alpha channel: plain colours
    }

    // Whole picture through Qwen: about 1 megapixel in its own shape (sides multiples of 32), decoded in "41".
    private static void WholePictureQwen(JsonObject g, string prompt, int width, int height)
    {
        var k = Math.Sqrt(1_000_000.0 / ((double)width * height));
        int Side(double v) => Math.Clamp((int)Math.Round(v * k / 32) * 32, 256, 2048);
        g["34"] = Node("ImageScale", new { image = Out("1", 0), upscale_method = "lanczos", width = Side(width), height = Side(height), crop = "disabled" });
        Qwen(g, prompt, Out("34", 0), null);
    }

    // Whole picture through Kontext (scaled to its ~1 megapixel), decoded in "41". `keepShape`: scaled to about
    // 1 megapixel in its exact shape instead of Kontext's nearest preferred size (a concealed part is pasted back: a
    // changed shape would shift it against the picture around).
    private static void WholePicture(JsonObject g, string prompt, (int Width, int Height)? keepShape = null)
    {
        if (keepShape is { } s)
        {
            var k = Math.Sqrt(1_000_000.0 / ((double)s.Width * s.Height));
            int Side(double v) => Math.Clamp((int)Math.Round(v * k / 16) * 16, 256, 2048);
            g["34"] = Node("ImageScale", new { image = Out("1", 0), upscale_method = "lanczos", width = Side(s.Width), height = Side(s.Height), crop = "disabled" });
        }
        else g["34"] = Node("FluxKontextImageScale", new { image = Out("1", 0) });
        g["35"] = Node("VAEEncode", new { pixels = Out("34", 0), vae = Out("32", 0) });
        Kontext(g, prompt, Out("35", 0), Out("35", 0));
    }

    private static void Nomos(JsonObject g, JsonArray image)
    {
        g["60"] = Node("UpscaleModelLoader", new { model_name = "4xNomosWebPhoto_RealPLKSR.safetensors" });
        g["61"] = Node("ImageUpscaleWithModel", new { upscale_model = Out("60", 0), image });
    }

    private static JsonObject Save(JsonObject g, JsonArray image, string jobId)
    {
        g["99"] = Node("SaveImage", new { images = image, filename_prefix = "akashic-" + jobId });
        return g;
    }

    private static JsonObject Restore(string name, string jobId)
    {
        var g = new JsonObject { ["1"] = Node("LoadImage", new { image = name }) };
        WholePicture(g, RestorePrompt);
        Nomos(g, Out("41", 0));
        return Save(g, Out("61", 0), jobId);
    }

    private static object Crop(JsonArray image, JsonArray mask, int target, int expand, int blend, double context, bool fillHoles) =>
        Crop(image, mask, target, target, expand, blend, context, fillHoles);

    private static object Crop(JsonArray image, JsonArray mask, int targetWidth, int targetHeight, int expand, int blend, double context, bool fillHoles) => new
    {
        image, mask, downscale_algorithm = "bilinear", upscale_algorithm = "bicubic",
        preresize = false, preresize_mode = "ensure minimum resolution", preresize_min_width = 1024, preresize_min_height = 1024,
        preresize_max_width = 16384, preresize_max_height = 16384, mask_fill_holes = fillHoles, mask_expand_pixels = expand, mask_invert = false,
        mask_blend_pixels = blend, mask_hipass_filter = 0.1, extend_for_outpainting = false, extend_up_factor = 1.0, extend_down_factor = 1.0,
        extend_left_factor = 1.0, extend_right_factor = 1.0, context_from_mask_extend_factor = context, output_resize_to_target_size = true,
        output_target_width = targetWidth, output_target_height = targetHeight, output_padding = "32", device_mode = "gpu (much faster)",
    };

    // The zone: painted (transparency of the upload), found from a text by SAM 3.1, or both added together; null if none.
    private static JsonArray? Zone(JsonObject g, bool painted, string? maskText)
    {
        JsonArray? mask = painted ? Out("1", 1) : null;
        if (string.IsNullOrWhiteSpace(maskText)) return mask;
        g["50"] = Node("CheckpointLoaderSimple", new { ckpt_name = "sam3.1_multiplex_fp16.safetensors" });
        g["51"] = Node("CLIPTextEncode", new { text = maskText, clip = Out("50", 1) });
        g["52"] = Node("SAM3_Detect", new { model = Out("50", 0), image = Out("1", 0), conditioning = Out("51", 0), threshold = 0.4, refine_iterations = 2, individual_masks = false });
        if (mask is null) return Out("52", 0);
        g["53"] = Node("MaskComposite", new { destination = Out("1", 1), source = Out("52", 0), x = 0, y = 0, operation = "add" });
        return Out("53", 0);
    }

    /// <summary>
    /// The zone to erase, grown by about 1 % of the picture's size (at least 8 px). Painted by hand, a zone stops
    /// right on the object's edge: its thin outline was left behind, then kept and copied by the AI as a real edge
    /// (seen on a removed person). Growing it takes that outline in; the zone's soft edge still blends it.
    /// </summary>
    private static JsonArray Grown(JsonObject g, JsonArray mask, int width, int height)
    {
        g["54"] = Node("GrowMask", new { mask, expand = Math.Max(8, (int)Math.Round(Math.Max(width, height) * 0.01)), tapered_corners = true });
        return Out("54", 0);
    }

    // LaMa empties the zone first (zoomed in at its own scale), when asked; returns the picture to draw on.
    private static JsonArray Erased(JsonObject g, JsonArray mask, bool erase)
    {
        if (!erase) return Out("1", 0);
        g["20"] = Node("INPAINT_LoadInpaintModel", new { model_name = "big-lama.pt" });
        g["21"] = Node("InpaintCropImproved", Crop(Out("1", 0), mask, 512, 10, 16, 2.5, true));
        g["22"] = Node("INPAINT_InpaintWithModel", new { inpaint_model = Out("20", 0), image = Out("21", 1), mask = Out("21", 2), seed = 0 });
        g["23"] = Node("InpaintStitchImproved", new { stitcher = Out("21", 0), inpainted_image = Out("22", 0) });
        return Out("23", 0);
    }

    /// <summary>
    /// The other engine, RealVisXL (SDXL), kept "just in case" next to Kontext: it only redraws a zone (inpainting,
    /// zoomed to 1024 px, soft edge, the rest identical), from the sentence as a description of what must be there.
    /// </summary>
    private static JsonObject EditSdxl(string name, string jobId, string prompt, bool painted, string? maskText, bool erase, int width, int height)
    {
        var g = new JsonObject { ["1"] = Node("LoadImage", new { image = name }) };
        var mask = Zone(g, painted, maskText) ?? throw new InvalidOperationException("RealVisXL a besoin d'une zone.");
        if (erase) mask = Grown(g, mask, width, height);
        var basePicture = Erased(g, mask, erase);
        g["2"] = Node("CheckpointLoaderSimple", new { ckpt_name = "realvisxl_v5_fp16.safetensors" });
        g["3"] = Node("CLIPTextEncode", new { text = prompt + ", photo, natural light, realistic, detailed", clip = Out("2", 1) });
        g["4"] = Node("CLIPTextEncode", new { text = "blurry, lowres, deformed, watermark, text, signature, jpeg artifacts, cartoon", clip = Out("2", 1) });
        g["10"] = Node("InpaintCropImproved", Crop(basePicture, mask, 1024, 8, 32, 3.0, false));
        g["11"] = Node("DifferentialDiffusion", new { model = Out("2", 0) });
        g["12"] = Node("InpaintModelConditioning", new { positive = Out("3", 0), negative = Out("4", 0), vae = Out("2", 2), pixels = Out("10", 1), mask = Out("10", 2), noise_mask = true });
        g["5"] = Node("KSampler", new
        {
            model = Out("11", 0), positive = Out("12", 0), negative = Out("12", 1), latent_image = Out("12", 2), seed = Seed(),
            steps = 30, cfg = 6.0, sampler_name = "dpmpp_2m", scheduler = "karras", denoise = 1.0,
        });
        g["6"] = Node("VAEDecode", new { samples = Out("5", 0), vae = Out("2", 2) });
        g["13"] = Node("InpaintStitchImproved", new { stitcher = Out("10", 0), inpainted_image = Out("6", 0) });
        return Save(g, Out("13", 0), jobId);
    }

    /// <summary>
    /// The size Kontext draws a painted zone at: the zone with half its size again as context, at about 1 megapixel,
    /// keeping its shape (a tall zone is drawn tall). A fixed 1024 square squeezed a tall zone about five times and the
    /// result came back blurry. Null (square crop, more context) when the zone is also found from words: its size is
    /// only known in ComfyUI.
    /// </summary>
    private static (int Width, int Height)? Shaped(SKRectI? zone, string? maskText, int grow, int width, int height)
    {
        if (zone is not { } z || !string.IsNullOrWhiteSpace(maskText)) return null;
        var w = Math.Min(width, (z.Width + 2.0 * grow) * 1.5);
        var h = Math.Min(height, (z.Height + 2.0 * grow) * 1.5);
        var k = Math.Sqrt(1_000_000 / (w * h));
        int Side(double v) => Math.Clamp((int)(v * k) / 64 * 64, 256, 2048);
        return (Side(w), Side(h));
    }

    private static JsonObject Edit(string name, string jobId, string prompt, bool painted, string? maskText, bool erase, int width, int height, SKRectI? zone, bool concealed = false, bool qwen = false)
    {
        var g = new JsonObject { ["1"] = Node("LoadImage", new { image = name }) };

        // The zone: painted (transparency of the upload), found from a text by SAM 3.1, or both added together.
        JsonArray? mask = Zone(g, painted, maskText);

        if (mask is null)
        {
            // No zone: the whole picture follows the sentence; a large original gets its size back.
            if (qwen) WholePictureQwen(g, prompt, width, height);
            else WholePicture(g, prompt, concealed ? (width, height) : null);
            if ((long)width * height <= 1_300_000) return Save(g, Out("41", 0), jobId);
            Nomos(g, Out("41", 0));
            g["62"] = Node("ImageScale", new { image = Out("61", 0), upscale_method = "lanczos", width, height, crop = "disabled" });
            return Save(g, Out("62", 0), jobId);
        }

        // With a zone: Kontext draws the sentence in the zone only, zoomed to about 1 megapixel in its own shape, pasted
        // back with a soft edge: the rest stays identical, at full size.
        // Removing too («Effacer d'abord» or not): Kontext alone, on the real picture, following the sentence; nothing
        // is erased or filled before it. Tried on a removed person (2026-11-27), same zone and sentence: Kontext alone
        // gave the sharp result the user wanted; a LaMa pass first came out blurry (Kontext copies the picture it is
        // given) and a grey fill was kept as grey (4 tries out of 4). Kontext may leave the object in some tries:
        // several tries, keep the good one.
        // « Effacer d'abord » grows the zone by 1 %: painted on the object's edge, the zone left a faint line of its
        // outline (seen on the removed person's head); grown, the outline is redrawn too and the line is gone.
        var grow = erase ? Math.Max(8, (int)Math.Round(Math.Max(width, height) * 0.01)) : 0;
        if (erase) mask = Grown(g, mask, width, height);
        var shape = Shaped(zone, maskText, grow, width, height);
        g["10"] = Node("InpaintCropImproved", shape is { } t
            ? Crop(Out("1", 0), (JsonArray)mask.DeepClone(), t.Width, t.Height, 8, 32, 1.5, false)
            : Crop(Out("1", 0), (JsonArray)mask.DeepClone(), 1024, 1024, 8, 32, 3.0, false));
        g["35"] = Node("VAEEncode", new { pixels = Out("10", 1), vae = Out("32", 0) });
        g["43"] = Node("SetLatentNoiseMask", new { samples = Out("35", 0), mask = Out("10", 2) });
        if (qwen) Qwen(g, prompt, Out("10", 1), Out("43", 0));
        else Kontext(g, prompt, Out("35", 0), Out("43", 0));
        g["13"] = Node("InpaintStitchImproved", new { stitcher = Out("10", 0), inpainted_image = Out("41", 0) });
        return Save(g, Out("13", 0), jobId);
    }

    // ------------------------------------------------------------------ talking to ComfyUI

    private async Task<bool> UpAsync()
    {
        try
        {
            using var r = await _http.GetAsync("/system_stats");
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>Headless Ladder check only: a ComfyUI already running (another Akashic's, started quiet) is used as it
    /// is, never stopped by this process.</summary>
    internal static bool ShareRunningForCheck { get; set; }

    // The ComfyUI this app started writes no log (it was started for profile work).
    private bool _quietRun;

    private static string PidFile => Path.Combine(AppContext.BaseDirectory, "compute", "comfyui.pid");

    // `quiet` (a profile slot): a ComfyUI started now writes no log and leaves no process id file.
    private async Task EnsureRunningAsync(bool quiet = false)
    {
        if (await UpAsync())
        {
            Adopt();
            if (_adoptedQuiet) { _adoptedQuiet = false; await ForgetAllAsync(); }
            if (!quiet || _quietRun || ShareRunningForCheck) return;
            // Profile work needs a ComfyUI that keeps nothing: one this app started with a log is restarted quietly;
            // one started by hand (its log and records unknown) is not used.
            if (_process is not { HasExited: false })
                throw new InvalidOperationException("Un ComfyUI lancé à la main tourne déjà sur ce PC : ferme-le, Akashic en lancera un qui ne garde rien.");
            Stop();
            _process = null;
            for (var i = 0; i < 20 && await UpAsync(); i++) await Task.Delay(500);
        }
        var dir = Dir ?? throw new InvalidOperationException("Dossier ComfyUI non choisi.");
        if (_process is null || _process.HasExited)
        {
            var log = quiet ? "NUL" : Path.Combine(AppContext.BaseDirectory, "compute", "comfyui.log");
            if (!quiet) Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            // Through cmd, ComfyUI writes straight into its log file: nothing ties it to this app. Its output used to
            // come to the app through pipes; once the app was stopped abruptly, the ComfyUI left running could no
            // longer write and every job crashed ("OSError: [Errno 22] Invalid argument" in KSampler).
            var python = Path.Combine(dir, @"python_embeded\python.exe");
            var psi = new ProcessStartInfo("cmd.exe")
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                // --disable-assets and an in-memory database: ComfyUI's asset records (each uploaded picture, each model
                // loaded, with a content hash and a date, in user\comfyui.db) are never written.
                Arguments = $"/c \"\"{python}\" -s ComfyUI\\main.py --windows-standalone-build --disable-assets --database-url sqlite:///:memory: " +
                            $"--listen 127.0.0.1 --port 8188 --disable-auto-launch > \"{log}\" 2>&1\"",
            };
            _process = Process.Start(psi) ?? throw new InvalidOperationException("ComfyUI n'a pas pu démarrer.");
            _quietRun = quiet;
            if (!quiet) try { File.WriteAllText(PidFile, _process.Id.ToString()); } catch (IOException) { }
            WatchIdle();
        }
        for (var i = 0; i < 180; i++)
        {
            if (_process.HasExited) throw new InvalidOperationException(quiet ? "ComfyUI s'est arrêté au démarrage." : "ComfyUI s'est arrêté au démarrage (voir compute\\comfyui.log).");
            await Task.Delay(1000);
            if (await UpAsync()) return;
        }
        throw new InvalidOperationException("ComfyUI ne répond pas après 3 minutes.");
    }

    private void WatchIdle()
    {
        _lastUse = DateTime.UtcNow;
        if (_idleTimer is not null) return;
        _idleTimer = new Timer(_ => StopIfIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop(); // never left running once Akashic is closed
    }

    /// <summary>
    /// A ComfyUI already answering may be the one an earlier run of this app started (and that run was closed
    /// abruptly): it is taken back, so it is still stopped when idle. One started by hand is left alone.
    /// </summary>
    private void Adopt()
    {
        if (_process is { HasExited: false }) return;
        if (AdoptQuiet()) return;
        try
        {
            if (!File.Exists(PidFile)) return;
            var earlier = Process.GetProcessById(int.Parse(File.ReadAllText(PidFile).Trim()));
            if (earlier.ProcessName is not ("cmd" or "python")) return;
            _process = earlier;
            WatchIdle();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or InvalidOperationException) { }
    }

    /// <summary>
    /// A quiet ComfyUI (no log, no process id file) that an earlier run of this app started and could not stop (the app
    /// was closed abruptly) is known by its command line: this app's exact one, output to NUL. It is taken back as a
    /// quiet run, so profile work uses it and it is still stopped when idle. Before, it was taken for one started by
    /// hand and the game's preparation stopped on it (2026-12-03).
    /// </summary>
    private bool AdoptQuiet()
    {
        var dir = Dir;
        if (dir is null) return false;
        var python = Path.Combine(dir, @"python_embeded\python.exe");
        try
        {
            using var search = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'cmd.exe'");
            foreach (System.Management.ManagementObject p in search.Get())
                using (p)
                {
                    var line = p["CommandLine"] as string;
                    if (line is null || !line.Contains(python, StringComparison.OrdinalIgnoreCase) ||
                        !line.Contains("--disable-assets") || !line.Contains("--port 8188") || !line.Contains("> \"NUL\"")) continue;
                    _process = Process.GetProcessById(Convert.ToInt32(p["ProcessId"]));
                    _quietRun = true;
                    _adoptedQuiet = true; // the killed run's prompt may still be queued or in its history
                    WatchIdle();
                    return true;
                }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException
                                       or ArgumentException or InvalidOperationException or UnauthorizedAccessException) { }
        return false;
    }

    // The ComfyUI this app started is stopped after a while without work (its memory goes back to the computer).
    private void StopIfIdle()
    {
        if (_process is null || _process.HasExited || DateTime.UtcNow - _lastUse < StopAfter || _gate.CurrentCount == 0) return;
        try { _process.Kill(entireProcessTree: true); _process.WaitForExit(5000); } catch (InvalidOperationException) { }
        _process = null;
        SweepStyleFiles();
        SweepInputFiles();
    }

    /// <summary>Stops the ComfyUI this app started (when the app closes).</summary>
    public void Stop()
    {
        try { if (_process is { HasExited: false }) { _process.Kill(entireProcessTree: true); _process.WaitForExit(5000); } } catch (InvalidOperationException) { }
        SweepStyleFiles(); // ComfyUI may hold a style copy open until it stops: gone now
        SweepInputFiles(); // and an upload of a run cut by the stop
    }

    /// <summary>At start: style copies and uploads a ComfyUI held open when the app last closed (or a cut run) are deleted.</summary>
    public static void SweepAtStart() { try { Instance.SweepStyleFiles(); Instance.SweepInputFiles(); } catch (Exception) { } }

    // Set when a quiet ComfyUI left by a killed run is taken back: its queue and history are emptied before use.
    private bool _adoptedQuiet;

    /// <summary>Empties a quiet ComfyUI's queue and history (only profile work uses one): what a killed run sent is gone.</summary>
    private async Task ForgetAllAsync()
    {
        try
        {
            using (await _http.PostAsync("/queue", new StringContent("{\"clear\":true}", System.Text.Encoding.UTF8, "application/json"))) { }
            using (await _http.PostAsync("/interrupt", new StringContent("", System.Text.Encoding.UTF8, "application/json"))) { }
            await Task.Delay(1000); // an interrupted run lands in the history as it ends
            using (await _http.PostAsync("/history", new StringContent("{\"clear\":true}", System.Text.Encoding.UTF8, "application/json"))) { }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        SweepInputFiles();
    }

    private async Task<string> UploadAsync(byte[] png, string name)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(png);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(content, "image", name);
        form.Add(new StringContent("true"), "overwrite");
        using var r = await _http.PostAsync("/upload/image", form);
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("name").GetString()!;
    }

    /// <summary>How a result comes back: saved in ComfyUI's output (hub jobs), over the websocket, or as a preview.</summary>
    private enum Output { Saved, Socket, Preview }

    /// <summary>The way that leaves nothing on disk when this ComfyUI can (its SaveImageWebsocket node), else a preview
    /// (a file in ComfyUI's temp folder, read then deleted at once).</summary>
    private async Task<Output> QuietOutputAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync("/object_info/SaveImageWebsocket"));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("SaveImageWebsocket", out _) ? Output.Socket : Output.Preview;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return Output.Preview; }
    }

    /// <summary>Runs a graph (its output node "99") and returns the picture it made (PNG bytes).</summary>
    private async Task<byte[]> RunGraphAsync(JsonObject graph, Output output, List<string> produced, List<string> prompts)
    {
        if (output != Output.Saved)
        {
            // The same picture, sent another way: never written to ComfyUI's output folder.
            var images = ((JsonObject)graph["99"]!["inputs"]!)["images"]!.DeepClone();
            graph["99"] = new JsonObject
            {
                ["class_type"] = output == Output.Socket ? "SaveImageWebsocket" : "PreviewImage",
                ["inputs"] = new JsonObject { ["images"] = images },
            };
        }
        if (output == Output.Socket) return await OverSocketAsync(graph, prompts);

        var id = await QueueAsync(graph, null);
        prompts.Add(id);
        var (file, subfolder, type) = await WaitAsync(id);
        var dir = Dir;
        string? full = dir is null ? null : Path.Combine(dir, "ComfyUI", type == "temp" ? "temp" : "output", subfolder, file);
        if (full is not null) produced.Add(full);
        try
        {
            return await _http.GetByteArrayAsync($"/view?filename={Uri.EscapeDataString(file)}&subfolder={Uri.EscapeDataString(subfolder)}&type={Uri.EscapeDataString(type)}");
        }
        finally
        {
            if (output == Output.Preview && full is not null) TryDelete(full); // read: gone at once
        }
    }

    private async Task<string> QueueAsync(JsonObject graph, string? clientId)
    {
        var request = new JsonObject { ["prompt"] = graph };
        if (clientId is not null) request["client_id"] = clientId;
        using var queued = await _http.PostAsync("/prompt", new StringContent(request.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
        var answer = await queued.Content.ReadAsStringAsync();
        if (!queued.IsSuccessStatusCode) throw new InvalidOperationException("ComfyUI a refusé le travail : " + Shorten(answer));
        using var doc = JsonDocument.Parse(answer);
        return doc.RootElement.GetProperty("prompt_id").GetString()!;
    }

    private async Task<(string File, string Subfolder, string Type)> WaitAsync(string id)
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < TimeSpan.FromMinutes(20))
        {
            await Task.Delay(1500);
            using var doc = JsonDocument.Parse(await _http.GetStringAsync("/history/" + id));
            if (!doc.RootElement.TryGetProperty(id, out var entry)) continue;
            var status = entry.TryGetProperty("status", out var s) ? s : default;
            if (status.ValueKind == JsonValueKind.Object && status.TryGetProperty("status_str", out var st) && st.GetString() == "error")
                throw new InvalidOperationException("ComfyUI a échoué : " + Failure(status));
            if (entry.TryGetProperty("outputs", out var outputs) && outputs.TryGetProperty("99", out var save)
                && save.TryGetProperty("images", out var images) && images.GetArrayLength() > 0)
            {
                var image = images[0];
                string Text(string key, string fallback) => image.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;
                return (Text("filename", ""), Text("subfolder", ""), Text("type", "output"));
            }
        }
        throw new InvalidOperationException("ComfyUI n'a pas fini en 20 minutes.");
    }

    /// <summary>
    /// Runs a graph whose output is SaveImageWebsocket: the picture comes as a binary message of the websocket while
    /// that node runs (a PNG after a small header), never as a file.
    /// </summary>
    private async Task<byte[]> OverSocketAsync(JsonObject graph, List<string> prompts)
    {
        var clientId = Guid.NewGuid().ToString("N");
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:8188/ws?clientId={clientId}"), limit.Token);
        var id = await QueueAsync(graph, clientId);
        prompts.Add(id);
        string? running = null;
        byte[]? picture = null;
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                System.Net.WebSockets.WebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(buffer, limit.Token);
                    if (received.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) throw new InvalidOperationException("ComfyUI a fermé la connexion.");
                    message.Write(buffer, 0, received.Count);
                } while (!received.EndOfMessage);

                if (received.MessageType == System.Net.WebSockets.WebSocketMessageType.Binary)
                {
                    // Previews of the sampler may come too (JPEG): only a PNG sent while the output node runs is the result.
                    if (running == "99" && PngIn(message.GetBuffer(), (int)message.Length) is { } png) picture = png;
                    continue;
                }
                using var doc = JsonDocument.Parse(message.ToArray());
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
                var prompt = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("prompt_id", out var p) ? p.GetString() : null;
                if (prompt != id) continue;
                switch (type)
                {
                    case "executing":
                        running = data.TryGetProperty("node", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                        if (running is null) return picture ?? throw new InvalidOperationException("ComfyUI n'a rien renvoyé.");
                        break;
                    case "execution_success":
                        return picture ?? throw new InvalidOperationException("ComfyUI n'a rien renvoyé.");
                    case "execution_error":
                        string Text(string key) => data.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                        throw new InvalidOperationException("ComfyUI a échoué : " + Shorten($"{Text("node_type")} : {Text("exception_type")} {Text("exception_message")}".Trim()));
                    case "execution_interrupted":
                        throw new InvalidOperationException("ComfyUI a interrompu le travail.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("ComfyUI n'a pas fini en 20 minutes.");
        }
        finally
        {
            try { if (socket.State == System.Net.WebSockets.WebSocketState.Open) await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
            catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or InvalidOperationException) { }
        }
    }

    /// <summary>The PNG inside a binary message of ComfyUI (after its header of a few bytes), or null.</summary>
    private static byte[]? PngIn(byte[] message, int length)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var at = message.AsSpan(0, Math.Min(length, 64 * 1024)).IndexOf(signature);
        return at < 0 ? null : message.AsSpan(at, length - at).ToArray();
    }

    /// <summary>Takes these prompts (their graphs: the sentence, the file names) out of ComfyUI's history.</summary>
    private async Task ForgetAsync(List<string> prompts)
    {
        if (prompts.Count == 0) return;
        try
        {
            var body = new JsonObject { ["delete"] = new JsonArray(prompts.Select(p => (JsonNode)p).ToArray()) }.ToJsonString();
            using var r = await _http.PostAsync("/history", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { /* ComfyUI gone: its history went with it */ }
    }

    /// <summary>The error ComfyUI reported, readable: the step and its message (else the raw status, shortened).</summary>
    private static string Failure(JsonElement status)
    {
        if (status.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
            foreach (var m in messages.EnumerateArray())
                if (m.ValueKind == JsonValueKind.Array && m.GetArrayLength() == 2 && m[0].GetString() == "execution_error")
                {
                    var e = m[1];
                    string Text(string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                    return Shorten($"{Text("node_type")} : {Text("exception_type")} {Text("exception_message")}".Trim());
                }
        return Shorten(status.GetRawText());
    }

    private static string Shorten(string s) => s.Length > 300 ? s[..300] + "…" : s;

    // The files a job left in ComfyUI's folders (full paths of the results): the upload and the results are deleted.
    private void Cleanup(List<string> uploaded, List<string> produced)
    {
        var dir = Dir;
        if (dir is null) return;
        foreach (var name in uploaded) TryDelete(Path.Combine(dir, @"ComfyUI\input", name));
        foreach (var full in produced) TryDelete(full);
    }

    private static void TryDelete(string path)
    {
        AkashicRecords.Infrastructure.Storage.Wipe.File(path);
    }
}