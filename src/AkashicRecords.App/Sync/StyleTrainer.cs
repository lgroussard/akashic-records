using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using SkiaSharp;

namespace AkashicRecords.App.Sync;

/// <summary>
/// Makes a style from pictures of the profile (« Créer un style… » on an album), on this computer:
///  - each picture is looked at by Qwen3-VL (ComfyUi.LookAsync): does it show the goal, a caption of everything else,
///    and where faces are (they get no weight in the training, so no one's face is learnt);
///  - the trainer (ai-toolkit, the folder next to ComfyUI's) runs with the recipe tested by hand (Qwen Image 2.1
///    Turbo int8 + turbo training adapter, rank 32, 512 px, masks), memory watched;
///  - the result is stored as a style (encrypted, synced), then the work folder — the pictures in clear, the caches,
///    the checkpoints — is deleted. A folder left by a run that was cut is deleted at the next start; one whose
///    training finished while the profile was closed is cut down to its result at the next start (any mode) and
///    imported at the next opening of the profile.
/// </summary>
public sealed class StyleTrainer
{
    public static StyleTrainer Instance { get; } = new();

    private const string WorkPrefix = "job-";

    /// <summary>One picture of the set: its PNG (in memory), the face mask, what Qwen3-VL said, what the user kept.</summary>
    public sealed class Item
    {
        public required string Source { get; init; }
        public required byte[] Png { get; init; }
        public byte[]? FaceMask { get; set; }
        public bool Shows { get; set; } = true;
        public bool HasFace { get; set; }
        public string View { get; set; } = "";
        public string Caption { get; set; } = "";
        public bool Keep { get; set; } = true;
        public string? Error { get; set; }
        /// <summary>Where the goal is, in thousandths of the width and height (x0, y0, x1, y1), when Qwen3-VL said.</summary>
        public int[]? Box { get; set; }
        /// <summary>A close-up cut from another item around its box.</summary>
        public bool Detail { get; init; }
    }

    /// <summary>
    /// The close-up of an item: its box grown by half on each side (Qwen3-VL's boxes are rough), at least 40 % of the
    /// picture's short side, within the picture; null when that would be most of the picture anyway.
    /// </summary>
    public static Item? CloseUp(Item item)
    {
        if (item.Box is not { Length: 4 } b) return null;
        using var source = SKBitmap.Decode(item.Png);
        if (source is null) return null;
        int W = source.Width, H = source.Height;
        double x0 = b[0] * W / 1000.0, y0 = b[1] * H / 1000.0, x1 = b[2] * W / 1000.0, y1 = b[3] * H / 1000.0;
        if (x1 <= x0 || y1 <= y0) return null;
        // The box grown by a quarter of its size on each side (Qwen3-VL's boxes are rough), each side at least a third
        // of the picture's, within the picture; kept when it is clearly closer than the picture (under 70 % of it).
        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
        double w = Math.Clamp((x1 - x0) * 1.5, W / 3.0, W), h = Math.Clamp((y1 - y0) * 1.5, H / 3.0, H);
        if (w * h > 0.7 * W * H) return null;
        var rect = SKRectI.Create((int)Math.Clamp(cx - w / 2, 0, W - w), (int)Math.Clamp(cy - h / 2, 0, H - h), (int)w, (int)h);
        byte[]? Crop(byte[]? png)
        {
            if (png is null) return null;
            using var full = SKBitmap.Decode(png);
            if (full is null) return null;
            // The face mask may come at another size than the picture.
            var r = full.Width == W && full.Height == H ? rect
                : SKRectI.Create(rect.Left * full.Width / W, rect.Top * full.Height / H, Math.Max(1, rect.Width * full.Width / W), Math.Max(1, rect.Height * full.Height / H));
            using var cut = new SKBitmap(r.Width, r.Height);
            if (!full.ExtractSubset(cut, r)) return null;
            using var image = SKImage.FromBitmap(cut);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        var png = Crop(item.Png);
        if (png is null) return null;
        return new Item
        {
            Source = item.Source, Png = png, FaceMask = Crop(item.FaceMask), Detail = true, Shows = true, HasFace = item.HasFace,
            View = item.View, Caption = "close-up, " + item.Caption, Keep = item.Keep,
        };
    }

    // ------------------------------------------------------------------ the trainer on this computer

    /// <summary>The trainer's folder (ai-toolkit: run.py and its venv), next to ComfyUI's, or null.</summary>
    public static string? ToolkitDir
    {
        get
        {
            var comfy = ComputeService.Instance.ComfyUiDir;
            if (string.IsNullOrWhiteSpace(comfy)) return null;
            var dir = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(comfy)) ?? "", "ai-toolkit");
            return File.Exists(Path.Combine(dir, "run.py")) && File.Exists(Python(dir)) ? dir : null;
        }
    }

    private static string Python(string toolkit) => Path.Combine(toolkit, @"venv\Scripts\python.exe");

    private static string? Adapter(string toolkit) =>
        new[] { Path.Combine(toolkit, ".local", "adapters"), Path.Combine(toolkit, "adapters") }
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*turbo*adapter*.safetensors"))
            .FirstOrDefault();

    /// <summary>Why a style cannot be trained here, or null when it can.</summary>
    public static string? Missing()
    {
        if (ComfyUi.Instance.Missing() is { } comfy) return comfy;
        if (ToolkitDir is not { } toolkit) return "L'outil d'entraînement (ai-toolkit) n'est pas à côté du dossier ComfyUI.";
        if (Adapter(toolkit) is null) return "L'adaptateur d'entraînement « turbo » manque dans ai-toolkit\\.local\\adapters.";
        var comfyDir = ComputeService.Instance.ComfyUiDir!;
        if (!File.Exists(Path.Combine(comfyDir, @"ComfyUI\models\detection\mediapipe_face_fp32.safetensors")))
            return "Le détecteur de visages manque dans ComfyUI (models\\detection\\mediapipe_face_fp32.safetensors).";
        return null;
    }

    // ------------------------------------------------------------------ 1. looking at the pictures

    public static byte[] PrepareSource(string storedPath)
    {
        var bytes = MediaStorage.ReadAllBytes(storedPath);
        using var bitmap = SKBitmap.Decode(bytes) ?? throw new InvalidOperationException("Image illisible.");
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
        var k = Math.Min(1.0, 1536.0 / Math.Max(bitmap.Width, bitmap.Height));
        using var scaled = k < 1 ? bitmap.Resize(new SKImageInfo((int)(bitmap.Width * k), (int)(bitmap.Height * k)), new SKSamplingOptions(SKCubicResampler.Mitchell)) : null;
        using var image = SKImage.FromBitmap(scaled ?? bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string Question(string goal) =>
        $$"""
        You prepare a training set for an image add-on that must learn this concept: "{{goal}}".
        Look at the picture and answer in JSON only, no other text:
        {"shows_concept": true or false (is the concept itself clearly visible, not just something similar),
         "view": "front" or "back" or "side" or "other",
         "faces": true or false (is a human face visible),
         "box": [x0, y0, x1, y1] the tight box around where the concept itself is visible, as fractions of the image width and height times 1000 (0 to 1000),
         "caption": "one line describing everything EXCEPT the concept itself: colours and materials, other garments or objects, pose, framing, background, lighting"}
        """;

    public static async Task LookAsync(Item item, string goal)
    {
        try
        {
            var (answer, mask) = await ComfyUi.Instance.LookAsync(item.Png, Question(goal));
            item.FaceMask = mask;
            var json = answer[(answer.IndexOf('{') is var a and >= 0 ? a : 0)..];
            json = json[..(json.LastIndexOf('}') is var b and >= 0 ? b + 1 : json.Length)];
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            item.Shows = !r.TryGetProperty("shows_concept", out var s) || s.ValueKind != JsonValueKind.False;
            item.HasFace = r.TryGetProperty("faces", out var f) && f.ValueKind == JsonValueKind.True;
            item.View = r.TryGetProperty("view", out var v) ? v.GetString() ?? "" : "";
            item.Caption = r.TryGetProperty("caption", out var c) ? (c.GetString() ?? "").Trim() : "";
            item.Box = r.TryGetProperty("box", out var box) && box.ValueKind == JsonValueKind.Array && box.GetArrayLength() == 4
                && box.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Number)
                ? box.EnumerateArray().Select(e => Math.Clamp((int)Math.Round(e.GetDouble()), 0, 1000)).ToArray() : null;
            item.Keep = item.Shows;
            item.Error = null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
        {
            item.Error = ex is JsonException ? "réponse illisible" : ex.Message;
            item.Keep = false;
        }
    }

    // ------------------------------------------------------------------ 2. training

    public sealed record Progress(int Step, int Total, string Remaining, string Phase);

    // What a work folder says about itself (job.txt): the style's name and trigger, for an import after a restart;
    // in a profile it is in the SlotFile format (readable only with that profile's key), so the folder names nothing.
    private const string JobFile = "job.txt";
    private static string ResultOf(string work) => Path.Combine(work, "out", "s", "s.safetensors");

    /// <summary>
    /// Trains on the kept items and stores the result as a style called `name`. The trainer runs as its own process
    /// (its output in a file of the work folder): the window may close, the training goes on; if Akashic closes, the
    /// style is imported at the next opening of the profile (<see cref="SweepLeftovers"/>). Throws with a readable
    /// message when it fails or is stopped.
    /// </summary>
    public async Task<ImageStyle> TrainAsync(string name, IReadOnlyList<Item> items, IProgress<Progress> progress, CancellationToken cancel)
    {
        var window = progress;
        progress = new Relay(p => { window.Report(p); Status?.Invoke(p); });
        try
        {
            var style = await TrainCoreAsync(name, items, progress, cancel);
            Finished?.Invoke(style.Name, null);
            return style;
        }
        catch (Exception ex)
        {
            Finished?.Invoke(null, ex.Message);
            throw;
        }
    }

    /// <summary>Progress of the training in progress, from any thread (TrainingIndicator shows it).</summary>
    public static event Action<Progress>? Status;
    /// <summary>The training ended: the style's name, or the reason it did not (from any thread).</summary>
    public static event Action<string?, string?>? Finished;

    private sealed class Relay(Action<Progress> report) : IProgress<Progress>
    {
        public void Report(Progress value) => report(value);
    }

    /// <summary>
    /// A training found running when Akashic opens (started before it was closed): its progress is read from its file,
    /// and once it ends its style is imported (Sweep) — or nothing, when it was cut.
    /// </summary>
    private async Task WatchAsync(string toolkit, string work)
    {
        long read = 0;
        var pending = new System.Text.StringBuilder();
        var steps = 0;
        void Line(string line)
        {
            var m = StepLine.Match(line.Trim());
            if (!m.Success || !line.TrimStart().StartsWith("s:", StringComparison.Ordinal)) return;
            steps = int.Parse(m.Groups[2].Value);
            Status?.Invoke(new Progress(int.Parse(m.Groups[1].Value), steps, m.Groups[3].Value.Trim(), "Entraînement"));
        }
        Status?.Invoke(new Progress(0, 0, "", "Entraînement en cours (lancé avant la fermeture d'Akashic)"));
        while (TrainerOf(work) is not null)
        {
            await Task.Delay(2000);
            read = ReadNew(Path.Combine(work, "log.txt"), read, pending, Line);
        }
        var finished = File.Exists(ResultOf(work)) && File.Exists(Path.Combine(work, JobFile));
        Sweep(toolkit); // imports it (and says so) when it finished
        if (!finished) Finished?.Invoke(null, "L'entraînement s'est arrêté avant la fin.");
    }

    private async Task<ImageStyle> TrainCoreAsync(string name, IReadOnlyList<Item> items, IProgress<Progress> progress, CancellationToken cancel)
    {
        if (Missing() is { } missing) throw new InvalidOperationException(missing);
        var toolkit = ToolkitDir!;
        if (RunningJob(toolkit) is not null) throw new InvalidOperationException("Un entraînement est déjà en cours sur ce PC.");
        var kept = items.Where(i => i.Keep).ToList();
        if (kept.Count < 5) throw new InvalidOperationException("Il faut au moins 5 images gardées.");
        var trigger = Token(new StyleRepository(new SqliteConnectionFactory()).GetAll().Select(s => s.Trigger));

        Sweep(toolkit);
        var work = Path.Combine(toolkit, ".local", WorkPrefix + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            progress.Report(new Progress(0, 0, "", "Préparation des images"));
            var set = Path.Combine(work, "set");
            Directory.CreateDirectory(Path.Combine(set, "masks"));
            for (var i = 0; i < kept.Count; i++)
            {
                var stem = (i + 1).ToString("00");
                await File.WriteAllBytesAsync(Path.Combine(set, stem + ".png"), kept[i].Png, cancel);
                await File.WriteAllTextAsync(Path.Combine(set, stem + ".txt"), $"{trigger}, {kept[i].Caption}".TrimEnd(' ', ','), cancel);
                await File.WriteAllBytesAsync(Path.Combine(set, "masks", stem + ".png"), TrainingMask(kept[i]), cancel);
            }
            WriteJob(work, name + "\n" + trigger);
            var steps = Math.Clamp((int)Math.Round(kept.Count * 80 / 50.0) * 50, 800, 1500);
            var config = Path.Combine(work, "s.yaml");
            await File.WriteAllTextAsync(config, Config(toolkit, work, set, trigger, steps), cancel);

            progress.Report(new Progress(0, steps, "", "Libération de la carte graphique"));
            await ComfyUi.Instance.StopForTrainingAsync();
            await RunAsync(toolkit, work, config, steps, progress, cancel);

            progress.Report(new Progress(steps, steps, "", "Chiffrement du style"));
            return await Task.Run(() => Store(name, trigger, ResultOf(work)), CancellationToken.None);
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    private static ImageStyle Store(string name, string trigger, string file)
    {
        var styles = new StyleRepository(new SqliteConnectionFactory());
        var taken = styles.GetAll().Select(s => s.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var final = name;
        for (var n = 2; taken.Contains(final); n++) final = $"{name} {n}";
        var stored = new MediaStorage().ImportStyleFile(file);
        var now = DateTime.UtcNow;
        var style = new ImageStyle
        {
            Name = final, Trigger = trigger, Words = "", CreatedAt = now, UpdatedAt = now,
            Layers = [new StyleLayer(stored, 1.0, final + ".safetensors")],
        };
        style.Id = styles.Add(style);
        SyncService.Instance.NotifyLocalChange();
        return style;
    }

    /// <summary>Stops the training in progress (its work folder is then deleted).</summary>
    public void Stop()
    {
        if (ToolkitDir is { } toolkit && RunningJob(toolkit) is { } job) Kill(job);
    }

    // The trainer of a work folder is the cmd.exe (and its python) whose id is in pid.txt there.
    private static Process? TrainerOf(string work)
    {
        try
        {
            var file = Path.Combine(work, "pid.txt");
            if (!File.Exists(file)) return null;
            var p = Process.GetProcessById(int.Parse(File.ReadAllText(file).Trim()));
            return p.ProcessName.Equals("cmd", StringComparison.OrdinalIgnoreCase) && !p.HasExited ? p : null;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or InvalidOperationException) { return null; }
    }

    private static IEnumerable<string> WorkFolders(string toolkit)
    {
        var local = Path.Combine(toolkit, ".local");
        return Directory.Exists(local) ? Directory.EnumerateDirectories(local, WorkPrefix + "*") : [];
    }

    private static string? RunningJob(string toolkit) => WorkFolders(toolkit).FirstOrDefault(w => TrainerOf(w) is not null);

    private static void Kill(string work)
    {
        try { TrainerOf(work)?.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    // A word the model does not know, unused by the other styles: the style's trigger.
    private static string Token(IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        const string consonants = "bcdfghjklmnpqrstvwxz";
        while (true)
        {
            var t = new string([consonants[Random.Shared.Next(16, 20)], consonants[Random.Shared.Next(consonants.Length)], consonants[Random.Shared.Next(consonants.Length)]]);
            if (!used.Contains(t)) return t;
        }
    }

    // White = learnt, black = ignored: each face found, grown by half, is left out.
    private static byte[] TrainingMask(Item item)
    {
        using var source = SKBitmap.Decode(item.Png);
        using var mask = new SKBitmap(source.Width, source.Height);
        using (var canvas = new SKCanvas(mask))
        {
            canvas.Clear(SKColors.White);
            if (item.FaceMask is { } face && SKBitmap.Decode(face) is { } f)
            {
                using (f)
                {
                    var (x0, y0, x1, y1) = (int.MaxValue, int.MaxValue, -1, -1);
                    for (var y = 0; y < f.Height; y += 2)
                    for (var x = 0; x < f.Width; x += 2)
                        if (f.GetPixel(x, y).Red > 127) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
                    if (x1 >= 0)
                    {
                        var sx = (float)source.Width / f.Width; var sy = (float)source.Height / f.Height;
                        var (cx, cy) = ((x0 + x1) / 2f * sx, (y0 + y1) / 2f * sy);
                        var (rx, ry) = ((x1 - x0) * sx * 0.75f, (y1 - y0) * sy * 0.8f);
                        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                        canvas.DrawOval(cx, cy, rx, ry, black);
                    }
                }
            }
        }
        using var image = SKImage.FromBitmap(mask);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string Config(string toolkit, string work, string set, string trigger, int steps)
    {
        string P(string p) => p.Replace('\\', '/');
        var model = Path.Combine(ComputeService.Instance.ComfyUiDir!, @"ComfyUI\models\diffusion_models\qwen_image_2.1_turbo_int8_convrot.safetensors");
        return $$"""
            job: extension
            config:
              name: "s"
              process:
                - type: 'sd_trainer'
                  training_folder: "{{P(Path.Combine(work, "out"))}}"
                  device: cuda:0
                  network:
                    type: "lora"
                    linear: 32
                    linear_alpha: 32
                  save:
                    dtype: float16
                    save_every: 100000
                    max_step_saves_to_keep: 1
                  datasets:
                    - folder_path: "{{P(set)}}"
                      mask_path: "{{P(Path.Combine(set, "masks"))}}"
                      mask_min_value: 0.0
                      caption_ext: "txt"
                      caption_dropout_rate: 0.05
                      cache_latents_to_disk: true
                      resolution: [ 512 ]
                  trigger_word: "{{trigger}}"
                  train:
                    batch_size: 1
                    cache_text_embeddings: true
                    steps: {{steps}}
                    gradient_accumulation: 1
                    train_unet: true
                    train_text_encoder: false
                    gradient_checkpointing: true
                    noise_scheduler: "flowmatch"
                    timestep_type: "shift"
                    optimizer: "adamw8bit"
                    lr: 1e-4
                    dtype: bf16
                    disable_sampling: true
                  model:
                    name_or_path: "{{P(model)}}"
                    extras_name_or_path: "Qwen/Qwen-Image-2.1"
                    arch: "qwen_image_2"
                    quantize: true
                    qtype: "convrot8"
                    quantize_te: true
                    qtype_te: "convrot8"
                    low_vram: true
                    layer_offloading: true
                    layer_offloading_transformer_percent: 1.0
                    layer_offloading_text_encoder_percent: 0.0
                    assistant_lora_path: "{{P(Adapter(toolkit)!)}}"
                    model_kwargs:
                      turbo: true
                      rgba: false
                  sample:
                    sampler: "flowmatch"
                    sample_every: 100000
                    width: 512
                    height: 512
                    prompts:
                      - "{{trigger}}"
                    neg: ""
                    seed: 42
                    guidance_scale: 1.0
                    sample_steps: 8
            meta:
              name: "s"
              version: '1.0'
            """;
    }

    private static readonly Regex StepLine = new(@"(\d+)/(\d+) \[[^<\]]*<([^,\]]+)", RegexOptions.Compiled);

    private async Task RunAsync(string toolkit, string work, string config, int steps, IProgress<Progress> progress, CancellationToken cancel)
    {
        var log = Path.Combine(work, "log.txt");
        // Through cmd, the trainer writes into its own file: nothing ties it to this app (it outlives a closed Akashic).
        var psi = new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = toolkit, UseShellExecute = false, CreateNoWindow = true,
            Arguments = $"/c \"\"{Python(toolkit)}\" run.py \"{config}\" > \"{log}\" 2>&1\"",
        };
        psi.Environment["MODELS_PATH"] = Path.Combine(ComputeService.Instance.ComfyUiDir!, @"ComfyUI\models");
        var hf = Path.Combine(toolkit, ".local", "hf");
        if (Directory.Exists(hf)) psi.Environment["HF_HOME"] = hf;
        psi.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        psi.Environment["PYTORCH_ALLOC_CONF"] = "expandable_segments:True";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        var tail = new Queue<string>();
        var phase = "Chargement du modèle";
        void Line(string line)
        {
            line = line.Trim();
            if (line.Length == 0) return;
            tail.Enqueue(line);
            while (tail.Count > 40) tail.Dequeue();
            if (line.Contains("Caching latents")) phase = "Préparation des images";
            else if (line.Contains("Caching text")) phase = "Préparation des légendes";
            var m = StepLine.Match(line);
            if (m.Success && line.StartsWith("s:", StringComparison.Ordinal))
                progress.Report(new Progress(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value.Trim(), "Entraînement"));
            else progress.Report(new Progress(0, steps, "", phase));
        }

        using var shell = Process.Start(psi) ?? throw new InvalidOperationException("L'outil d'entraînement n'a pas pu démarrer.");
        await File.WriteAllTextAsync(Path.Combine(work, "pid.txt"), shell.Id.ToString(), CancellationToken.None);
        string? stoppedFor = null;
        using var registration = cancel.Register(() => { stoppedFor = "Arrêté."; Kill(work); });
        long read = 0;
        var pending = new StringBuilder();
        var low = 0;
        while (!shell.HasExited)
        {
            await Task.Delay(1000);
            read = ReadNew(log, read, pending, Line);
            low = AvailableMegabytes() < 150 ? low + 1 : 0;
            if (low >= 20) { stoppedFor = "Arrêté : la mémoire de l'ordinateur était pleine (ferme d'autres programmes, puis réessaie)."; Kill(work); }
        }
        ReadNew(log, read, pending, Line);
        if (pending.Length > 0) Line(pending.ToString());
        if (stoppedFor is not null) throw new InvalidOperationException(stoppedFor);
        if (!File.Exists(ResultOf(work)))
        {
            var last = tail.LastOrDefault(l => l.Contains("Error") || l.Contains("error")) ?? tail.LastOrDefault() ?? "";
            throw new InvalidOperationException("L'entraînement a échoué" + (last.Length > 0 ? " : " + (last.Length > 240 ? last[..240] + "…" : last) : "."));
        }
    }

    // Reads what was added to the trainer's file since `from`, line by line (a carriage return also ends a line).
    private static long ReadNew(string path, long from, StringBuilder pending, Action<string> line)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (f.Length <= from) return from;
            f.Seek(from, SeekOrigin.Begin);
            var bytes = new byte[f.Length - from];
            var n = f.Read(bytes, 0, bytes.Length);
            foreach (var c in Encoding.UTF8.GetString(bytes, 0, n))
            {
                if (c is '\r' or '\n') { if (pending.Length > 0) line(pending.ToString()); pending.Clear(); }
                else pending.Append(c);
            }
            return from + n;
        }
        catch (IOException) { return from; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length; public uint Load; public ulong TotalPhys; public ulong AvailPhys; public ulong TotalPage; public ulong AvailPage;
        public ulong TotalVirtual; public ulong AvailVirtual; public ulong AvailExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static long AvailableMegabytes()
    {
        var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref s) ? (long)(s.AvailPhys / (1024 * 1024)) : long.MaxValue;
    }

    // Work folders left behind: one still training is left alone. Once its trainer has stopped, a folder with a
    // result keeps only that result and job.txt (the pictures, captions, masks, caches, checkpoints and log are wiped,
    // in normal mode too); in the profile whose key reads its job.txt, the result is imported and the folder deleted.
    // A folder with no result is deleted. A result another profile made stays (trimmed) until that profile opens.
    private void Sweep(string toolkit)
    {
        foreach (var d in WorkFolders(toolkit).ToList())
        {
            if (TrainerOf(d) is not null) continue;
            if (!File.Exists(ResultOf(d))) { DeleteFolder(d); continue; }
            Trim(d);
            if (!AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot) continue;
            var job = ReadJob(d);
            if (job is null) continue; // not this profile's
            var parts = job.Split('\n');
            if (parts.Length < 2) { DeleteFolder(d); continue; }
            try { var style = Store(parts[0].Trim(), parts[1].Trim(), ResultOf(d)); Finished?.Invoke(style.Name, null); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { continue; }
            DeleteFolder(d);
        }
    }

    // job.txt: in a profile, in the SlotFile format under the profile's file key; outside one, plain.
    private static void WriteJob(string work, string text)
    {
        var path = Path.Combine(work, JobFile);
        if (AkashicRecords.Infrastructure.Configuration.AppPaths.Slot is { } slot)
            AkashicRecords.Infrastructure.Storage.SlotFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(text), slot.FileKey);
        else File.WriteAllText(path, text);
    }

    // job.txt as this profile reads it; null when absent or written under another profile's key.
    private static string? ReadJob(string work)
    {
        var path = Path.Combine(work, JobFile);
        try
        {
            if (!File.Exists(path)) return null;
            if (!AkashicRecords.Infrastructure.Storage.SlotFile.HasHeader(path)) return File.ReadAllText(path); // older plain file
            if (AkashicRecords.Infrastructure.Configuration.AppPaths.Slot is not { } slot) return null;
            return Encoding.UTF8.GetString(AkashicRecords.Infrastructure.Storage.SlotFile.ReadAllBytes(path, slot.FileKey));
        }
        catch (Exception) { return null; }
    }

    /// <summary>Wipes everything in a work folder but its result (out\s\s.safetensors) and job.txt.</summary>
    internal static void Trim(string work)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { Path.GetFullPath(ResultOf(work)), Path.GetFullPath(Path.Combine(work, JobFile)) };
        foreach (var f in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).ToList())
            if (!keep.Contains(Path.GetFullPath(f))) AkashicRecords.Infrastructure.Storage.Wipe.File(f);
        foreach (var sub in Directory.EnumerateDirectories(work, "*", SearchOption.AllDirectories).OrderByDescending(s => s.Length).ToList())
            if (!Directory.EnumerateFileSystemEntries(sub).Any())
                try { Directory.Delete(sub); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // Normal mode: a training still running when the profile closed is trimmed as soon as its trainer stops.
    private static async Task TrimWhenDoneAsync(string work)
    {
        while (TrainerOf(work) is not null) await Task.Delay(5000);
        if (Directory.Exists(work)) { if (File.Exists(ResultOf(work))) Trim(work); else DeleteFolder(work); }
    }

    private static void DeleteFolder(string dir)
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(dir); attempt++)
        {
            if (!AkashicRecords.Infrastructure.Storage.Wipe.Folder(dir)) Thread.Sleep(1000);
        }
    }

    /// <summary>At start: deletes what a cut run left (a training started before may still be running: watched).</summary>
    public static void SweepLeftovers()
    {
        try
        {
            if (ToolkitDir is not { } t) return;
            Instance.Sweep(t);
            if (RunningJob(t) is not { } running) return;
            if (AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot) _ = Instance.WatchAsync(t, running);
            else _ = Task.Run(() => TrimWhenDoneAsync(running));
        }
        catch (Exception) { }
    }

    /// <summary>A training is running on this computer (maybe started before Akashic was last closed).</summary>
    public static bool Busy => ToolkitDir is { } t && RunningJob(t) is not null;
}
