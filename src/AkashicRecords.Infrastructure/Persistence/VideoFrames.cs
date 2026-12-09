using System.Diagnostics;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// A video's poster: its frame at 1 s (the first one, for a shorter video) as a JPEG, by the ffmpeg of the tools
/// folder, written to its standard output (no file). Default mode: ffmpeg reads the stored file. In a profile slot it
/// reads the decrypted content from its standard input, and when that fails (an mp4 whose index is at its end cannot be
/// read without seeking) from a URL of the loopback server (LocalMediaServer), which it can seek in.
/// </summary>
public static class VideoFrames
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>The ffmpeg to use instead of looking for one (tests).</summary>
    public static string? Override { get; set; }

    /// <summary>tools\ffmpeg.exe next to the app, else ffmpeg on the PATH, else null.</summary>
    public static string? Ffmpeg
    {
        get
        {
            if (Override is { Length: > 0 } chosen) return File.Exists(chosen) ? chosen : null;
            var bundled = Path.Combine(AppContext.BaseDirectory, "tools", OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(bundled)) return bundled;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir.Trim(), OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }

    /// <summary>
    /// Default mode: the file under `root`\cache\posters where the PC keeps a video's poster (VideoPosters), keyed by the
    /// video's full path, length and write time; null when the video is not on disk. Read it before the video goes.
    /// </summary>
    public static string? PosterCacheFile(string root, string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists) return null;
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{fullPath.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..32];
        return Path.Combine(root, "cache", "posters", key + ".jpg");
    }

    /// <summary>The poster of a stored video (full path), at most `maxSide` pixels; null when it cannot be made.</summary>
    public static byte[]? PosterOfStored(string fullPath, int maxSide)
    {
        if (!AppPaths.InSlot) return File.Exists(fullPath) ? Poster(fullPath, null, maxSide) : null;
        if (!DataFiles.Exists(fullPath)) return null;
        // Readable from the start (its index before its frames): from standard input.
        bool streamable;
        try { using (var s = DataFiles.OpenRead(fullPath)) streamable = ReadableFromStart(s); }
        catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException) { return null; }
        if (streamable && Poster("pipe:0", () => DataFiles.OpenRead(fullPath), maxSide) is { } viaPipe) return viaPipe;
        var url = LocalMediaServer.Register(() => DataFiles.OpenRead(fullPath), MediaKinds.VideoContentType(MediaStorage.DisplayName(fullPath)),
            Path.GetExtension(MediaStorage.DisplayName(fullPath)));
        try { return Poster(url, null, maxSide); }
        finally { LocalMediaServer.Unregister(url); }
    }

    /// <summary>False for an ISO media file (mp4, mov…) whose index (moov) comes after its frames (mdat): read in
    /// order, it would have to go through all of them first. True otherwise (Matroska, WebM, "fast start" mp4).</summary>
    public static bool ReadableFromStart(Stream s)
    {
        Span<byte> box = stackalloc byte[16];
        long at = 0;
        for (var i = 0; i < 64 && at + 8 <= s.Length; i++)
        {
            s.Position = at;
            if (s.ReadAtLeast(box[..8], 8, throwOnEndOfStream: false) < 8) return true;
            var size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(box);
            var type = System.Text.Encoding.ASCII.GetString(box.Slice(4, 4));
            if (i == 0 && type != "ftyp") return true; // not an ISO media file
            if (type == "moov") return true;
            if (type == "mdat") return false;
            if (size == 1)
            {
                if (s.ReadAtLeast(box.Slice(8, 8), 8, throwOnEndOfStream: false) < 8) return true;
                size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(box.Slice(8, 8));
            }
            if (size < 8) return true;
            at += size;
        }
        return true;
    }

    /// <summary>The poster of `input` (a path, a URL, or "pipe:0" with `stdin` giving what to feed it).</summary>
    public static byte[]? Poster(string input, Func<Stream>? stdin, int maxSide)
    {
        if (Ffmpeg is not { } exe) return null;
        return Frame(exe, input, stdin, maxSide, seek: true) ?? Frame(exe, input, stdin, maxSide, seek: false);
    }

    private static byte[]? Frame(string exe, string input, Func<Stream>? stdin, int maxSide, bool seek)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        if (stdin is null) psi.ArgumentList.Add("-nostdin");
        if (seek) { psi.ArgumentList.Add("-ss"); psi.ArgumentList.Add("1"); }
        foreach (var a in new[] { "-i", input, "-frames:v", "1", "-an",
                     "-vf", $"scale='min({maxSide},iw)':'min({maxSide},ih)':force_original_aspect_ratio=decrease",
                     "-q:v", "4", "-f", "image2pipe", "-c:v", "mjpeg", "pipe:1" })
            psi.ArgumentList.Add(a);

        Process? p;
        try { p = Process.Start(psi); }
        catch (Exception) { return null; }
        if (p is null) return null;
        using (p)
        {
            var output = new MemoryStream();
            var reading = p.StandardOutput.BaseStream.CopyToAsync(output);
            _ = p.StandardError.ReadToEndAsync();
            Task feeding = Task.CompletedTask;
            if (stdin is not null)
            {
                feeding = Task.Run(() =>
                {
                    try
                    {
                        using var source = stdin();
                        using var pipe = p.StandardInput.BaseStream;
                        var buffer = new byte[64 * 1024];
                        int n;
                        while ((n = source.Read(buffer, 0, buffer.Length)) > 0) pipe.Write(buffer, 0, n);
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
                    }
                    catch (Exception) { /* ffmpeg had enough and closed its input, or the source failed */ }
                });
            }
            if (!p.WaitForExit(Limit))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }
            try { reading.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { }
            try { feeding.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { }
            var jpeg = output.ToArray();
            return p.ExitCode == 0 && jpeg.Length > 2 && jpeg[0] == 0xFF && jpeg[1] == 0xD8 ? jpeg : null;
        }
    }
}
