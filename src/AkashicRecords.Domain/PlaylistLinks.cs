namespace AkashicRecords.Domain;

/// <summary>
/// A pasted link that also names a playlist (« watch?v=…&amp;list=… »). The hub downloads every track of a link that
/// names a list; before sending such a link, the apps ask whether the whole list is wanted, because a video opened
/// from a YouTube mix carries the mix in its link without anyone choosing it. A mix is a list YouTube makes up by
/// itself (its id starts with « RD »), not one somebody put together. The phone has the same rules
/// (music/PlaylistLinks.kt); the cases both must pass are in tests/playlist-links.tsv.
/// </summary>
public static class PlaylistLinks
{
    public enum Kind { None, Playlist, Mix }

    // Query parameters that only say where the video sits in its list: they go with the list.
    private static readonly string[] ListParams = ["list", "index", "start_radio", "pp"];

    public static Kind KindOf(string url)
    {
        var list = Param(url, "list");
        if (string.IsNullOrEmpty(list)) return Kind.None;
        return list.StartsWith("RD", StringComparison.Ordinal) ? Kind.Mix : Kind.Playlist;
    }

    /// <summary>True when the link also points at one video (a choice exists), false for a bare playlist link.</summary>
    public static bool HasVideo(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.IsNullOrEmpty(Param(url, "v"))) return true;
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.Trim('/');
        return (host == "youtu.be" && path.Length > 0) || path.StartsWith("shorts/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same link without its list: only the video is downloaded.</summary>
    public static string VideoOnly(string url)
    {
        var q = url.IndexOf('?');
        if (q < 0) return url;
        var hash = url.IndexOf('#', q);
        var query = hash < 0 ? url[(q + 1)..] : url[(q + 1)..hash];
        var kept = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !ListParams.Contains(p.Split('=')[0], StringComparer.OrdinalIgnoreCase));
        var rest = string.Join("&", kept);
        return url[..q] + (rest.Length > 0 ? "?" + rest : "");
    }

    private static string? Param(string url, string name)
    {
        var q = url.IndexOf('?');
        if (q < 0) return null;
        foreach (var part in url[(q + 1)..].Split('#')[0].Split('&'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Equals(name, StringComparison.OrdinalIgnoreCase)) return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return null;
    }
}
