using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace AkashicRecords.Hub;

/// <summary>
/// Music downloads done by the hub: the devices queue a link or a "ytsearch1:title artist" search on the shared
/// board (DownloadStore); the hub runs yt-dlp, keeps the audio in its blob store and adds the track to the
/// catalogue itself (a MediaFile and a MusicTrack written under the device id "hub"), exactly as if a device had
/// synchronised it. Each device then lists it at its next sync, streams it, and keeps it if asked (PC: all).
/// What is downloaded, and respecting each source's terms of use, stays the user's responsibility, as with the
/// apps' own downloaders.
/// </summary>
public sealed class DownloadWorker(HubOptions options, HubStore store, BlobStore blobs, DownloadStore board, RequestLog log) : BackgroundService
{
    // What the devices see of the tool (shown on the board).
    public static string? ToolVersion { get; private set; }
    public static string? ToolProblem { get; private set; }
    public static string? Current { get; private set; }

    private DateTime _lastUpdate = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var next = board.TakeNext();
            if (next is null)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(2), stop); } catch (OperationCanceledException) { return; }
                continue;
            }
            var (job, folder) = next.Value;
            Current = job.Label;
            string? path = null, error = null;
            try
            {
                // A link that names a list: one job per track, in the same zone (the apps ask first whether the list
                // is wanted; « only this video » sends the link without its list).
                if (HasList(job.Query)) await ExpandAsync(job, stop);
                else path = await RunAsync(job, folder, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return; // left "running": queued again at the next start
            }
            catch (Exception ex)
            {
                error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            }
            Current = null;
            board.Finish(job.Id, path, error);
            log.Info(error is null ? $"download done: {path}" : $"download failed: {job.Label}: {error}");
        }
    }

    // ------------------------------------------------------------------ the tool

    private string ManagedTool => Path.Combine(options.ToolDir, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "yt-dlp.exe" : "yt-dlp");

    /// <summary>The yt-dlp to run: the configured one, or the hub's own copy, fetched on first use and updated daily.</summary>
    private async Task<string> ToolAsync(CancellationToken ct)
    {
        if (options.YtDlp.Length > 0)
        {
            if (!File.Exists(options.YtDlp)) throw new InvalidOperationException($"yt-dlp introuvable : {options.YtDlp}");
            await VersionAsync(options.YtDlp, ct);
            return options.YtDlp;
        }
        var tool = ManagedTool;
        if (!File.Exists(tool))
        {
            Directory.CreateDirectory(options.ToolDir);
            var asset = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "yt-dlp.exe"
                : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "yt-dlp_linux_aarch64" : "yt-dlp_linux";
            log.Info($"fetching yt-dlp ({asset}) from its GitHub releases");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var bytes = await http.GetByteArrayAsync($"https://github.com/yt-dlp/yt-dlp/releases/latest/download/{asset}", ct);
            var temp = tool + ".part";
            await File.WriteAllBytesAsync(temp, bytes, ct);
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            File.Move(temp, tool, overwrite: true);
            _lastUpdate = DateTime.UtcNow;
        }
        else if (DateTime.UtcNow - _lastUpdate > TimeSpan.FromHours(24))
        {
            // YouTube changes often and refuses an old yt-dlp: refresh it once a day. A failed update keeps the old one.
            _lastUpdate = DateTime.UtcNow;
            try { await RunToolAsync(tool, ["-U"], TimeSpan.FromMinutes(3), ct); } catch (Exception ex) { log.Info($"yt-dlp update failed: {ex.Message}"); }
        }
        await VersionAsync(tool, ct);
        return tool;
    }

    private async Task VersionAsync(string tool, CancellationToken ct)
    {
        if (ToolVersion is not null) return;
        var (code, output, _) = await RunToolAsync(tool, ["--version"], TimeSpan.FromSeconds(30), ct);
        ToolVersion = code == 0 ? output.Trim() : null;
    }

    private static async Task<(int Code, string Out, string Err)> RunToolAsync(string tool, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a); // one argument each: nothing is ever parsed by a shell
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp n'a pas démarré.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("yt-dlp a mis trop de temps.");
        }
        return (p.ExitCode, await stdout, await stderr);
    }

    // ------------------------------------------------------------------ a playlist

    /// <summary>True when a link names a list (« list=… »): every track of it is wanted.</summary>
    public static bool HasList(string query) =>
        query.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        && System.Text.RegularExpressions.Regex.IsMatch(query, @"[?&]list=[^&#]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Reads the list (titles only, nothing downloaded) and puts each track on the board in the job's zone.
    private async Task ExpandAsync(DownloadJob job, CancellationToken ct)
    {
        string tool;
        try { tool = await ToolAsync(ct); ToolProblem = null; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ToolProblem = ex.Message;
            throw new InvalidOperationException($"yt-dlp indisponible : {ex.Message}");
        }
        var (code, output, err) = await RunToolAsync(tool, [
            "--flat-playlist", "--yes-playlist", "--playlist-end", "500", "--no-warnings",
            "--print", "%(id)s\t%(url)s\t%(title)s", "--", job.Query,
        ], TimeSpan.FromMinutes(5), ct);
        var added = 0;
        // Each track queued one millisecond after the previous: the board and the library (« Récents ») keep the list's order.
        var listedAt = DateTime.Now;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split('\t');
            if (p.Length < 3 || p[2] is "[Private video]" or "[Deleted video]") continue;
            var url = p[1].StartsWith("http", StringComparison.OrdinalIgnoreCase) ? p[1]
                : p[0] is { Length: > 0 } id && id != "NA" ? "https://www.youtube.com/watch?v=" + id : null;
            if (url is null || HasList(url) || !DownloadRoutes.ValidQuery(url)) continue;
            board.AddJob(url, p[2] is { Length: > 0 } t && t != "NA" ? t : url, job.ZoneId, job.AddedBy, graceSeconds: 0,
                addedAt: listedAt.AddMilliseconds(added));
            added++;
        }
        if (added == 0)
        {
            var why = err.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l => l.Contains("ERROR"));
            throw new InvalidOperationException(why?.Trim() ?? $"Playlist vide ou illisible (code {code}).");
        }
        board.Relabel(job.Id, $"Playlist : {added} titre{(added > 1 ? "s" : "")} mis au tableau");
    }

    // ------------------------------------------------------------------ one download

    private async Task<string> RunAsync(DownloadJob job, string folder, CancellationToken ct)
    {
        foreach (var type in new[] { "MusicTrack", "MediaFile" })
            if (!options.AcceptsEntityType(type))
                throw new InvalidOperationException($"Le hub n'accepte pas le type {type} (EntityTypes).");
        string tool;
        try
        {
            tool = await ToolAsync(ct);
            ToolProblem = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ToolProblem = ex.Message;
            throw new InvalidOperationException($"yt-dlp indisponible : {ex.Message}");
        }

        var work = Path.Combine(options.DownloadWorkDir, job.Id);
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        Directory.CreateDirectory(work);
        try
        {
            var args = new List<string>();
            args.AddRange(options.DownloadArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (options.Ffmpeg.Length > 0) args.AddRange(["--ffmpeg-location", options.Ffmpeg]);
            args.AddRange([
                "--no-playlist", "--no-mtime", "--no-progress",
                // Same file name as the apps' downloaders: "Title [id].mp3".
                "-o", Path.Combine(work, "%(title)s [%(id)s].%(ext)s"),
                // The song and artist when YouTube knows them (music videos), and the channel: the title is tidied with them.
                "--print", "after_move:%(filepath)s\t%(duration)s\t%(track)s\t%(artist)s\t%(channel)s",
                "--", job.Query,
            ]);
            // A failing post-step (e.g. the thumbnail) makes yt-dlp exit non-zero although the audio is there: the
            // file decides, and only an audio file counts. YouTube sometimes refuses the audio of a few tracks in a long
            // run while the thumbnail still comes: the thumbnail must never be kept as the song (2026-12-20: 22 covers
            // of a 71-track playlist became "tracks"). One more try after a pause, else the job fails and says why.
            string[]? printed = null;
            string? file = null;
            for (var attempt = 1; file is null; attempt++)
            {
                var (code, output, err) = await RunToolAsync(tool, args, TimeSpan.FromMinutes(20), ct);
                printed = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.Split('\t')).Where(p => p.Length >= 1 && File.Exists(p[0]) && IsAudio(p[0])).LastOrDefault();
                file = printed?[0] ?? Directory.EnumerateFiles(work).Where(IsAudio).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                if (file is not null) break;
                if (attempt >= 2)
                {
                    var lines = err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    var why = lines.LastOrDefault(l => l.Contains("ERROR")) ?? lines.LastOrDefault();
                    throw new InvalidOperationException(why?.Trim() ?? $"yt-dlp n'a pas rendu d'audio (code {code}).");
                }
                foreach (var f in Directory.EnumerateFiles(work)) try { File.Delete(f); } catch { }
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
            }
            double? duration = printed is { Length: >= 2 } && double.TryParse(printed[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
            string? Field(int i) => printed is { } p && p.Length > i && p[i] is { Length: > 0 } v && v != "NA" ? v : null;
            return await AddToCatalogueAsync(file, folder, duration, Field(2), Field(3), Field(4), job.AddedAt, ct);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { }
        }
    }

    private static readonly HashSet<string> AudioExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".opus", ".ogg", ".flac", ".wav", ".aac" };

    /// <summary>A finished audio file (never the thumbnail, a .part or the original video).</summary>
    public static bool IsAudio(string path) => AudioExtensions.Contains(Path.GetExtension(path));

    // A job's queue time (seconds, or milliseconds for a playlist's tracks); now when it cannot be read.
    private static DateTime AddedAt(string queuedAt) =>
        DateTime.TryParse(queuedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : DateTime.Now;

    /// <summary>Keeps the audio and lists it in the catalogue (MediaFile + MusicTrack), as a device's sync would.</summary>
    private async Task<string> AddToCatalogueAsync(string file, string folder, double? duration, string? song, string? artist,
        string? channel, string queuedAt, CancellationToken ct)
    {
        var name = Path.GetFileName(file);
        var rel = folder.Length > 0 ? $"{folder}/{name}" : name;
        var path = "music/" + rel;                                   // as sync_file lists it
        var filePath = "music\\" + rel.Replace('/', '\\');           // as the apps store MusicTrack.FilePath
        if (store.HasMusicPath(filePath)) return path;               // already in the catalogue: nothing to add

        string hash;
        await using (var s = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(s, ct)).ToLowerInvariant();
        await using (var s = File.OpenRead(file)) await blobs.SaveAsync(s, hash, options.MaxBlobBytes, ct);

        // Title and artist as the apps' scans now write them (MusicTitles): YouTube's song and artist when it has them,
        // else the video's name, tidied.
        var tidied = song is not null && artist is not null
            ? AkashicRecords.Domain.MusicTitles.Tidy(song, artist, folder, hintIsArtist: true)
            : AkashicRecords.Domain.MusicTitles.Tidy(Path.GetFileNameWithoutExtension(name), channel, folder);
        var size = new FileInfo(file).Length;
        var mediaFile = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["Path"] = path, ["Hash"] = hash, ["Size"] = size });
        var track = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["FilePath"] = filePath,
            ["Title"] = tidied.Title,
            ["Artist"] = tidied.Artist,
            ["Album"] = folder,                                     // the scanners' rule: album = the folder
            ["AddedAt"] = AddedAt(queuedAt).ToString("O"), // when it was queued: a playlist keeps its order, a retry its place
            ["DurationSeconds"] = duration,
            ["CoverImagePath"] = null,
        });
        // The file first, the track after: a device that sees the track can fetch the file at once.
        var result = store.Push(HubStore.HubDevice, [
            new Mutation(Guid.NewGuid().ToString(), "MediaFile", Guid.NewGuid().ToString(), 0, mediaFile, false),
            new Mutation(Guid.NewGuid().ToString(), "MusicTrack", Guid.NewGuid().ToString(), 0, track, false),
        ]);
        if (result.Results.Any(r => r.Status == MutationStatus.Conflict))
            throw new InvalidOperationException("Le catalogue a refusé le titre.");
        return path;
    }
}

/// <summary>The board's routes: every paired device reads and changes the same board.</summary>
public static class DownloadRoutes
{
    public sealed record JobRequest(string? Query, string? Label, string? ZoneId);
    public sealed record ZoneRequest(string? Name, string? Folder);
    public sealed record MoveRequest(string? ZoneId);

    public static void Map(WebApplication app, HubStore store, DownloadStore board, HubOptions options)
    {
        object Board() => new
        {
            enabled = options.Downloads,
            tool = new { version = DownloadWorker.ToolVersion, problem = DownloadWorker.ToolProblem, current = DownloadWorker.Current },
            zones = board.Zones(),
            jobs = board.Jobs(),
            folders = store.MusicFolders(),
        };

        app.MapGet("/downloads", () => Results.Ok(Board()));

        app.MapPost("/downloads/jobs", (JobRequest? req, HttpContext ctx) =>
        {
            if (!options.Downloads) return Results.Json(new { error = "downloads_disabled" }, statusCode: StatusCodes.Status403Forbidden);
            var query = req?.Query?.Trim() ?? "";
            if (!ValidQuery(query)) return Results.BadRequest(new { error = "query: a http(s) link or a ytsearch search" });
            if (req!.ZoneId is not null && board.Zone(req.ZoneId) is null) return Results.BadRequest(new { error = "unknown zone" });
            var label = string.IsNullOrWhiteSpace(req.Label) ? query.Replace("ytsearch1:", "") : req.Label.Trim();
            if (label.Length > 300) label = label[..300];
            var job = board.AddJob(query, label, req.ZoneId, (string)ctx.Items[HubApp.DeviceItem]!);
            return Results.Json(job, statusCode: StatusCodes.Status201Created);
        });

        app.MapPost("/downloads/jobs/{id}/zone", (string id, MoveRequest? req) =>
        {
            if (req?.ZoneId is not null && board.Zone(req.ZoneId) is null) return Results.BadRequest(new { error = "unknown zone" });
            return board.MoveJob(id, req?.ZoneId) ? Results.Ok(Board()) : Results.Conflict(new { error = "not movable" });
        });
        app.MapPost("/downloads/jobs/{id}/retry", (string id) => board.Retry(id) ? Results.Ok(Board()) : Results.Conflict(new { error = "not failed" }));
        app.MapDelete("/downloads/jobs/{id}", (string id) => board.DeleteJob(id) ? Results.Ok(Board()) : Results.Conflict(new { error = "running or unknown" }));
        app.MapPost("/downloads/clear-done", () => { board.ClearDone(); return Results.Ok(Board()); });

        app.MapPost("/downloads/zones", (ZoneRequest? req) =>
        {
            if (string.IsNullOrWhiteSpace(req?.Name) && string.IsNullOrWhiteSpace(req?.Folder)) return Results.BadRequest(new { error = "name or folder required" });
            return Results.Json(board.AddZone(req!.Name, req.Folder), statusCode: StatusCodes.Status201Created);
        });
        app.MapPost("/downloads/zones/{id}", (string id, ZoneRequest? req) =>
            string.IsNullOrWhiteSpace(req?.Name) ? Results.BadRequest(new { error = "name required" })
            : board.RenameZone(id, req!.Name!) ? Results.Ok(Board()) : Results.NotFound());
        app.MapDelete("/downloads/zones/{id}", (string id) => board.DeleteZone(id) ? Results.Ok(Board()) : Results.NotFound());
    }

    /// <summary>A link, or a yt-dlp search ("ytsearch1:..."); never something yt-dlp would read as an option.</summary>
    public static bool ValidQuery(string q) =>
        q.Length is > 0 and <= 2000 && !q.StartsWith('-') && !q.Any(char.IsControl)
        && (q.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || q.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || System.Text.RegularExpressions.Regex.IsMatch(q, "^ytsearch[0-9]*:.+"));
}
