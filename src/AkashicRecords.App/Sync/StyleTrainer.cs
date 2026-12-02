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
///    Turbo int8 + turbo training adapter, rank 32, 512 + 768 px, masks), memory watched;
///  - the result is stored as a style (encrypted, synced), then the work folder — the pictures in clear, the caches,
///    the checkpoints — is deleted. A folder left by a run that was cut is deleted at the next run.
/// </summary>
public sealed class StyleTrainer
{
    public static StyleTrainer Instance { get; } = new();

    private const string WorkPrefix = "job-";
    private Process? _process;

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

    public bool Running => _process is { HasExited: false };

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

    /// <summary>
    /// Trains on the kept items and stores the result as a style called `name`. Throws with a readable message when it
    /// fails or is stopped. The work folder is deleted in every case.
    /// </summary>
    public async Task<ImageStyle> TrainAsync(string name, IReadOnlyList<Item> items, IProgress<Progress> progress, CancellationToken cancel)
    {
        if (Missing() is { } missing) throw new InvalidOperationException(missing);
        var toolkit = ToolkitDir!;
        var kept = items.Where(i => i.Keep).ToList();
        if (kept.Count < 5) throw new InvalidOperationException("Il faut au moins 5 images gardées.");
        var styles = new StyleRepository(new SqliteConnectionFactory());
        var trigger = Token(styles.GetAll().Select(s => s.Trigger));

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
            var steps = Math.Clamp((int)Math.Round(kept.Count * 80 / 50.0) * 50, 800, 1500);
            var config = Path.Combine(work, "s.yaml");
            await File.WriteAllTextAsync(config, Config(toolkit, work, set, trigger, steps), cancel);

            progress.Report(new Progress(0, steps, "", "Libération de la carte graphique"));
            await ComfyUi.Instance.StopForTrainingAsync();
            var file = await RunAsync(toolkit, config, Path.Combine(work, "out", "s", "s.safetensors"), steps, progress, cancel);

            progress.Report(new Progress(steps, steps, "", "Chiffrement du style"));
            var stored = await Task.Run(() => new MediaStorage().ImportStyleFile(file), CancellationToken.None);
            var now = DateTime.UtcNow;
            var style = new ImageStyle
            {
                Name = name, Trigger = trigger, Words = "", CreatedAt = now, UpdatedAt = now,
                Layers = [new StyleLayer(stored, 1.0, name + ".safetensors")],
            };
            style.Id = styles.Add(style);
            SyncService.Instance.NotifyLocalChange();
            return style;
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    public void Stop()
    {
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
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
                      resolution: [ 512, 768 ]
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

    private async Task<string> RunAsync(string toolkit, string config, string result, int steps, IProgress<Progress> progress, CancellationToken cancel)
    {
        var psi = new ProcessStartInfo(Python(toolkit), $"run.py \"{config}\"")
        {
            WorkingDirectory = toolkit, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["MODELS_PATH"] = Path.Combine(ComputeService.Instance.ComfyUiDir!, @"ComfyUI\models");
        var hf = Path.Combine(toolkit, ".local", "hf");
        if (Directory.Exists(hf)) psi.Environment["HF_HOME"] = hf;
        psi.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        psi.Environment["HF_HUB_OFFLINE"] = "1";
        psi.Environment["PYTORCH_ALLOC_CONF"] = "expandable_segments:True";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        var tail = new Queue<string>();
        var phase = "Chargement du modèle";
        void Line(string line)
        {
            line = line.Trim();
            if (line.Length == 0) return;
            lock (tail) { tail.Enqueue(line); while (tail.Count > 40) tail.Dequeue(); }
            if (line.Contains("Caching latents")) phase = "Préparation des images";
            else if (line.Contains("Caching text")) phase = "Préparation des légendes";
            var m = StepLine.Match(line);
            if (m.Success && line.StartsWith("s:", StringComparison.Ordinal))
                progress.Report(new Progress(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value.Trim(), "Entraînement"));
            else progress.Report(new Progress(0, steps, "", phase));
        }

        _process = Process.Start(psi) ?? throw new InvalidOperationException("L'outil d'entraînement n'a pas pu démarrer.");
        var outTask = Pump(_process.StandardOutput, Line);
        var errTask = Pump(_process.StandardError, Line);
        string? stoppedFor = null;
        using var registration = cancel.Register(() => { stoppedFor = "Arrêté."; Stop(); });
        var guard = Task.Run(async () =>
        {
            var low = 0;
            while (_process is { HasExited: false })
            {
                await Task.Delay(2000);
                low = AvailableMegabytes() < 150 ? low + 1 : 0;
                if (low >= 10) { stoppedFor = "Arrêté : la mémoire de l'ordinateur était pleine (ferme d'autres programmes, puis réessaie)."; Stop(); }
            }
        });
        await _process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(outTask, errTask, guard);
        var exit = _process.ExitCode;
        _process.Dispose();
        _process = null;
        if (stoppedFor is not null) throw new InvalidOperationException(stoppedFor);
        if (exit != 0 || !File.Exists(result))
        {
            string last;
            lock (tail) last = tail.LastOrDefault(l => l.Contains("Error") || l.Contains("error")) ?? tail.LastOrDefault() ?? "";
            throw new InvalidOperationException("L'entraînement a échoué" + (last.Length > 0 ? " : " + (last.Length > 240 ? last[..240] + "…" : last) : "."));
        }
        return result;
    }

    // Reads a stream line by line, a carriage return also ending a line (progress bars).
    private static Task Pump(StreamReader reader, Action<string> line) => Task.Run(async () =>
    {
        var buffer = new char[4096];
        var current = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0)
            for (var i = 0; i < n; i++)
            {
                if (buffer[i] is '\r' or '\n') { if (current.Length > 0) line(current.ToString()); current.Clear(); }
                else current.Append(buffer[i]);
            }
        if (current.Length > 0) line(current.ToString());
    });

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

    // Work folders left by a run that was cut (the app closed, the computer stopped).
    private void Sweep(string toolkit)
    {
        if (Running) return;
        var local = Path.Combine(toolkit, ".local");
        if (!Directory.Exists(local)) return;
        foreach (var d in Directory.EnumerateDirectories(local, WorkPrefix + "*")) DeleteFolder(d);
    }

    private static void DeleteFolder(string dir)
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(dir); attempt++)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(1000); }
        }
    }

    /// <summary>At start: deletes what a cut run left (no training can be running yet).</summary>
    public static void SweepLeftovers()
    {
        try { if (ToolkitDir is { } t) Instance.Sweep(t); } catch (Exception) { }
    }
}
