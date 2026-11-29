using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace AkashicRecords.Hub;

/// <summary>
/// A copy of a video that any phone plays: GET /media/{hash}/play. iPhone videos (.mov) are HEVC, often 10-bit HDR or
/// Dolby Vision, which many Android phones cannot decode ("decoder failed"). The hub checks the file with ffprobe:
///  - already H.264 8-bit (yuv420p) with AAC or no sound: the original is served as it is;
///  - else a copy is made once by ffmpeg (H.264, at most 1920 px, HDR mapped to normal colours, AAC, fast start) and
///    kept in DataDir/playable/hh/hash.mp4. While it is being made the route answers 202: the device asks again.
/// The original is never changed. A copy goes with its file (BlobCleaner, ContentRemoval).
/// One conversion at a time: the mini-PC's CPU is shared with everything else.
/// </summary>
public sealed class PlayableVideos(HubOptions options, BlobStore blobs)
{
    public enum State { Original, Ready, Preparing, Failed, NotAVideo }

    public const int MaxSide = 1920;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly ConcurrentDictionary<string, Task> _making = new();
    private readonly ConcurrentDictionary<string, bool> _failed = new();
    private readonly ConcurrentDictionary<string, bool> _fine = new(); // probed: the original plays as it is

    public static string PathOf(HubOptions options, string hash) => Path.Combine(options.DataDir, "playable", hash[..2], hash + ".mp4");

    /// <summary>What to serve for a video: the original, its copy, or why neither yet. Starts the copy when needed.</summary>
    public async Task<(State State, string? File)> GetAsync(string hash, CancellationToken ct)
    {
        var source = blobs.PathOf(hash);
        var copy = PathOf(options, hash);
        if (File.Exists(copy)) return (State.Ready, copy);
        if (_fine.ContainsKey(hash)) return (State.Original, source);
        if (_failed.ContainsKey(hash)) return (State.Failed, null);
        if (_making.ContainsKey(hash)) return (State.Preparing, null);
        if (!Thumbnails.IsVideo(source)) return (State.NotAVideo, null);
        var probe = await ProbeAsync(source, ct);
        if (probe is { Fine: true }) { _fine[hash] = true; return (State.Original, source); }
        _ = _making.GetOrAdd(hash, h => Task.Run(() => MakeAsync(h, source, copy, probe?.Hdr == true)));
        return (State.Preparing, null);
    }

    private async Task MakeAsync(string hash, string source, string target, bool hdr)
    {
        await _gate.WaitAsync();
        var tmp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".part.mp4";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var scale = $"scale='if(gte(iw,ih),min({MaxSide},iw),-2)':'if(gte(iw,ih),-2,min({MaxSide},ih))'";
            // HDR (PQ / HLG) mapped to normal colours; without the zscale filter, plain conversion (colours a bit pale).
            const string toneMap = "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv";
            string[] Args(string filter) =>
            [
                "-v", "error", "-y", "-i", source, "-map", "0:v:0", "-map", "0:a:0?",
                "-vf", filter + ",format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", "23",
                "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", "-f", "mp4", tmp,
            ];
            var ok = (hdr && await RunAsync(Ffmpeg(), Args(toneMap + "," + scale), tmp)) || await RunAsync(Ffmpeg(), Args(scale), tmp);
            if (ok) File.Move(tmp, target, overwrite: true);
            else _failed[hash] = true;
        }
        catch (IOException) { _failed[hash] = true; }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { }
            _making.TryRemove(hash, out _);
            _gate.Release();
        }
    }

    private sealed record Probe(bool Fine, bool Hdr);

    private async Task<Probe?> ProbeAsync(string source, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Tool("ffprobe")) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "stream=codec_type,codec_name,pix_fmt,color_transfer", "-of", "json", source }) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync(ct);
            _ = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await p.WaitForExitAsync(timeout.Token);
            if (p.ExitCode != 0) return null;
            using var doc = JsonDocument.Parse(await output);
            bool fine = true, hdr = false, video = false;
            foreach (var s in doc.RootElement.GetProperty("streams").EnumerateArray())
            {
                string? Str(string n) => s.TryGetProperty(n, out var v) ? v.GetString() : null;
                var type = Str("codec_type");
                if (type == "video" && !video)
                {
                    video = true;
                    var transfer = Str("color_transfer");
                    hdr = transfer is "smpte2084" or "arib-std-b67";
                    fine &= Str("codec_name") == "h264" && Str("pix_fmt") == "yuv420p" && !hdr;
                }
                else if (type == "audio") fine &= Str("codec_name") is "aac" or "mp3";
            }
            return new Probe(fine && video, hdr);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null; // no ffprobe, unreadable file: try converting
        }
    }

    private string Ffmpeg() => Tool("ffmpeg");

    // ffprobe sits next to ffmpeg (same package): the Ffmpeg option names the file or the folder.
    private string Tool(string name)
    {
        var exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var f = options.Ffmpeg;
        if (f.Length == 0) return exe;
        if (Directory.Exists(f)) return Path.Combine(f, exe);
        return name == "ffmpeg" ? f : Path.Combine(Path.GetDirectoryName(f) ?? "", exe);
    }

    /// <summary>Runs ffmpeg; true when it ended well and wrote a non-empty file. A long video takes long: 3 h at most.</summary>
    private static async Task<bool> RunAsync(string exe, string[] args, string output)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process? p;
        try { p = Process.Start(psi); }
        catch (Exception) { return false; }
        if (p is null) return false;
        using (p)
        {
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromHours(3));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                return false;
            }
            return p.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
    }

    /// <summary>Removes the copy of a file that goes.</summary>
    public static void Forget(HubOptions options, string hash)
    {
        try { var f = PathOf(options, hash); if (File.Exists(f)) File.Delete(f); }
        catch (IOException) { }
    }
}
