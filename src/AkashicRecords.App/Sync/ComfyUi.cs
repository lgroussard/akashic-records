using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using AkashicRecords.App.Views;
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

    /// <summary>Does one job: returns the paths of its versions (PNG, one per try) in `work`.</summary>
    public async Task<List<string>> RunAsync(HubClient hub, HubComputeJob job, string work)
    {
        await _gate.WaitAsync();
        var uploaded = new List<string>();
        var produced = new List<string>();
        try
        {
            var (prompt, maskHash, maskText, erase, tries, engine, hideHash) = ReadParams(job);
            string? hideFile = null;
            if (engine == "sdxl" && !File.Exists(Path.Combine(Dir!, RealVisXlFile)))
                throw new InvalidOperationException("RealVisXL n'est pas dans ce ComfyUI (" + RealVisXlFile + ").");
            if (engine == "qwen" && QwenFiles.FirstOrDefault(f => !File.Exists(Path.Combine(Dir!, f))) is { } absentQwen)
                throw new InvalidOperationException("Qwen Image 2.1 n'est pas dans ce ComfyUI (" + absentQwen + ").");

            // The picture upright (orientation applied), with the painted zone as transparency: ComfyUI's LoadImage
            // turns transparency into its mask.
            var source = Path.Combine(work, "input" + Path.GetExtension(job.InputName).ToLowerInvariant());
            if (!await hub.DownloadFileAsync(job.InputHash, source)) throw new InvalidOperationException("L'image n'est plus sur le serveur.");
            string? maskFile = null;
            if (maskHash is not null)
            {
                maskFile = Path.Combine(work, "mask.png");
                if (!await hub.DownloadFileAsync(maskHash, maskFile)) throw new InvalidOperationException("Le masque n'est plus sur le serveur.");
            }
            // Hidden parts (painted with « Cacher à l'IA »): Kontext is only shown the rest — cut to its bounding box,
            // the hidden pixels inside it filled flat grey — and each result is put back into the whole picture with
            // the hidden parts restored exactly as they were.
            string? whole = null;
            SKRectI visible = default;
            if (hideHash is not null)
            {
                hideFile = Path.Combine(work, "hide.png");
                if (!await hub.DownloadFileAsync(hideHash, hideFile)) throw new InvalidOperationException("Le cache n'est plus sur le serveur.");
                whole = source;
                (source, maskFile, visible) = Conceal(whole, maskFile, hideFile, work);
            }
            var name = $"akashic-{job.Id}.png";
            var prepared = Path.Combine(work, name);
            var (width, height, zone) = Prepare(source, maskFile, prepared);

            await EnsureRunningAsync();
            uploaded.Add(await UploadAsync(prepared, name));

            // One run per try, each with its own seed: the versions differ, the user keeps one.
            var results = new List<string>();
            // A removal with Kontext is checked: when the painted zone barely changed, Kontext kept what was to be
            // removed (it does on some draws), and the try is drawn again with another seed, twice at most.
            var check = erase && engine != "sdxl" && maskFile is not null && job.Kind != "restore";
            for (var t = 0; t < tries; t++)
            {
                var result = Path.Combine(work, $"result-{t + 1}.png");
                for (var attempt = 0; ; attempt++)
                {
                    var graph = job.Kind == "restore" ? Restore(name, job.Id)
                        : engine == "sdxl" ? EditSdxl(name, job.Id, prompt!, maskFile is not null, maskText, erase, width, height)
                        : Edit(name, job.Id, prompt!, maskFile is not null, maskText, erase, width, height, zone, whole is not null, engine == "qwen");
                    var (file, subfolder) = await QueueAndWaitAsync(graph);
                    produced.Add(Path.Combine(subfolder, file));
                    var url = $"/view?filename={Uri.EscapeDataString(file)}&subfolder={Uri.EscapeDataString(subfolder)}&type=output";
                    await using (var stream = await _http.GetStreamAsync(url))
                    await using (var target = File.Create(result))
                        await stream.CopyToAsync(target);
                    if (!check || attempt == 2 || ZoneChange(source, result, maskFile!) >= KeptBelow) break;
                }
                if (whole is not null) Unconceal(whole, hideFile!, visible, result);
                results.Add(result);
            }
            return results;
        }
        finally
        {
            _lastUse = DateTime.UtcNow;
            Cleanup(uploaded, produced);
            _gate.Release();
        }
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

    /// <summary>How much the painted zone changed between the picture and a result (mean of the brightness difference).</summary>
    private static double ZoneChange(string before, string after, string maskFile)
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

    private static (string? Prompt, string? MaskHash, string? MaskText, bool Erase, int Tries, string Engine, string? HideHash) ReadParams(HubComputeJob job)
    {
        using var doc = JsonDocument.Parse(job.Params ?? "{}");
        var r = doc.RootElement;
        var tries = r.TryGetProperty("tries", out var n) && n.ValueKind == JsonValueKind.Number ? Math.Clamp(n.GetInt32(), 1, 4) : 1;
        if (job.Kind == "restore") return (RestorePrompt, null, null, false, tries, "kontext", null);
        string? Text(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var prompt = Text("prompt");
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("Demande de modification sans phrase.");
        return (prompt, Text("mask_hash"), Text("mask_text"), r.TryGetProperty("erase", out var e) && e.ValueKind == JsonValueKind.True,
            tries, Text("engine") ?? "kontext", Text("hide_hash"));
    }

    /// <summary>A mask (white = on, any size) at the given size, as 0-255 per pixel.</summary>
    private static byte[] MaskValues(string maskFile, int width, int height)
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
    private static (string Source, string? Mask, SKRectI Visible) Conceal(string whole, string? maskFile, string hideFile, string work)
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
        var source = Path.Combine(work, "concealed.png");
        Save(part, source);

        string? mask = null;
        if (maskFile is not null)
        {
            using var m = SKBitmap.Decode(maskFile) ?? throw new InvalidOperationException("Masque illisible.");
            using var full = m.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear));
            using var cut = new SKBitmap(rect.Width, rect.Height);
            full.ExtractSubset(cut, rect);
            mask = Path.Combine(work, "mask-concealed.png");
            Save(cut, mask);
        }
        return (source, mask, rect);
    }

    /// <summary>
    /// Puts a result drawn on the concealed part back into the whole picture (written over `result`): hidden pixels
    /// get their original back exactly; the original also fades out over a thin band around them, so whatever Kontext
    /// drew against the grey edge does not show. Outside the visible box nothing changes.
    /// </summary>
    private static void Unconceal(string whole, string hideFile, SKRectI visible, string result)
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
        Save(output, result);
    }

    /// <summary>Writes the upright picture as a PNG, the mask (white = zone, any size) as transparency. Returns its size
    /// and the painted zone's bounding box in its pixels (null without a painted zone).</summary>
    private static (int Width, int Height, SKRectI? Zone) Prepare(string source, string? maskFile, string target)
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
            Save(withAlpha, target);
            return (picture.Width, picture.Height, right < 0 ? null : new SKRectI(left, top, right + 1, bottom + 1));
        }
        Save(picture, target);
        return (picture.Width, picture.Height, null);
    }

    private static void Save(SKBitmap bitmap, string path)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("Encodage PNG impossible.");
        using var file = File.Create(path);
        data.SaveTo(file);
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
        g["33"] = Node("QwenImage21Cache", new { model = Out("30", 0), device = "auto", dtype = "default" });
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

    private static string PidFile => Path.Combine(AppContext.BaseDirectory, "compute", "comfyui.pid");

    private async Task EnsureRunningAsync()
    {
        if (await UpAsync())
        {
            Adopt();
            return;
        }
        var dir = Dir ?? throw new InvalidOperationException("Dossier ComfyUI non choisi.");
        if (_process is null || _process.HasExited)
        {
            var log = Path.Combine(AppContext.BaseDirectory, "compute", "comfyui.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            // Through cmd, ComfyUI writes straight into its log file: nothing ties it to this app. Its output used to
            // come to the app through pipes; once the app was stopped abruptly, the ComfyUI left running could no
            // longer write and every job crashed ("OSError: [Errno 22] Invalid argument" in KSampler).
            var python = Path.Combine(dir, @"python_embeded\python.exe");
            var psi = new ProcessStartInfo("cmd.exe")
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                Arguments = $"/c \"\"{python}\" -s ComfyUI\\main.py --windows-standalone-build --listen 127.0.0.1 --port 8188 --disable-auto-launch > \"{log}\" 2>&1\"",
            };
            _process = Process.Start(psi) ?? throw new InvalidOperationException("ComfyUI n'a pas pu démarrer.");
            try { File.WriteAllText(PidFile, _process.Id.ToString()); } catch (IOException) { }
            WatchIdle();
        }
        for (var i = 0; i < 180; i++)
        {
            if (_process.HasExited) throw new InvalidOperationException("ComfyUI s'est arrêté au démarrage (voir compute\\comfyui.log).");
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

    // The ComfyUI this app started is stopped after a while without work (its memory goes back to the computer).
    private void StopIfIdle()
    {
        if (_process is null || _process.HasExited || DateTime.UtcNow - _lastUse < StopAfter || _gate.CurrentCount == 0) return;
        try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _process = null;
    }

    /// <summary>Stops the ComfyUI this app started (when the app closes).</summary>
    public void Stop()
    {
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
    }

    private async Task<string> UploadAsync(string path, string name)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(await File.ReadAllBytesAsync(path));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(content, "image", name);
        form.Add(new StringContent("true"), "overwrite");
        using var r = await _http.PostAsync("/upload/image", form);
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("name").GetString()!;
    }

    private async Task<(string File, string Subfolder)> QueueAndWaitAsync(JsonObject graph)
    {
        var body = new JsonObject { ["prompt"] = graph }.ToJsonString();
        using var queued = await _http.PostAsync("/prompt", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        var answer = await queued.Content.ReadAsStringAsync();
        if (!queued.IsSuccessStatusCode) throw new InvalidOperationException("ComfyUI a refusé le travail : " + Shorten(answer));
        string id;
        using (var doc = JsonDocument.Parse(answer)) id = doc.RootElement.GetProperty("prompt_id").GetString()!;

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
                return (image.GetProperty("filename").GetString()!, image.TryGetProperty("subfolder", out var sub) ? sub.GetString() ?? "" : "");
            }
        }
        throw new InvalidOperationException("ComfyUI n'a pas fini en 20 minutes.");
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

    // The files a job left in ComfyUI's folders: the upload and the result are deleted (they live on the hub).
    private void Cleanup(List<string> uploaded, List<string> produced)
    {
        var dir = Dir;
        if (dir is null) return;
        foreach (var name in uploaded) TryDelete(Path.Combine(dir, @"ComfyUI\input", name));
        foreach (var name in produced) TryDelete(Path.Combine(dir, @"ComfyUI\output", name));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
