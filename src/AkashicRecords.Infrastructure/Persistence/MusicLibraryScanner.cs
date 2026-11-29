using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

// Scans the portable <exe>/music/ folder for audio files (.mp3, .m4a) and syncs them into the db.
// The user fills the folder themselves; no ID3 metadata is read (no external lib), so
// Title defaults to the file name and Artist stays empty until the user edits it.
public sealed class MusicLibraryScanner
{
    private readonly MusicTrackRepository _trackRepository;

    public MusicLibraryScanner(MusicTrackRepository trackRepository)
    {
        _trackRepository = trackRepository;
    }

    public static string MusicFolder => Configuration.AppPaths.InSlot ? Configuration.AppPaths.Folder("music") : Path.Combine(AppContext.BaseDirectory, "music");

    public IReadOnlyList<MusicTrack> ScanAndSync()
    {
        // A profile slot has no plain music folder to look through: its library is what its database holds.
        if (Configuration.AppPaths.InSlot) return _trackRepository.GetAll();

        List<string>? files = null;
        try
        {
            Directory.CreateDirectory(MusicFolder);
            files = AudioFiles().ToList();

            // Known tracks read once, then looked up in memory: one query per file (a fresh connection each time)
            // made every player opening cost seconds of CPU on a library of a few thousand files.
            var known = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (var track in _trackRepository.GetAll()) known.TryAdd(track.FilePath.Replace('\\', '/'), track);

            foreach (var fullPath in files)
            {
                try
                {
                    // Store a path relative to the exe folder so the app folder stays portable.
                    var relativePath = Path.Combine("music", UnderMusic(fullPath));
                    var album = AlbumFromPath(fullPath);

                    var existing = known.GetValueOrDefault(relativePath.Replace('\\', '/'));
                    if (existing is not null)
                    {
                        // Backfill / keep the album in sync with the folder the file now lives in.
                        if (existing.Album != album) _trackRepository.UpdateAlbum(existing.Id, album);
                        continue;
                    }

                    _trackRepository.Add(new MusicTrack
                    {
                        FilePath = relativePath,
                        Title = Path.GetFileNameWithoutExtension(fullPath),
                        Album = album,
                        AddedAt = DateTime.Now
                    });
                }
                catch
                {
                    // A single locked/odd file must not abort the whole scan.
                }
            }
        }
        catch
        {
            // Folder access issues shouldn't crash the app; just return whatever is already known.
        }

        // Prune rows whose files were deleted from disk, so the library never shows
        // tracks pointing at missing files (the "Sans album" ghost tracks).
        // Not when the folder could not be read or holds no audio at all: that is a music folder that is
        // missing (app copied without it, folder moved, drive not there), not a library the user emptied,
        // and pruning would delete every track with its moods, typed titles and artists.
        // Nor once the library is synchronised with the hub: the rows are then the catalogue of every device, and a
        // track whose file is not in this folder is a track kept on another device (or on the hub only), not a
        // ghost. Deleting the row here would delete the track, its moods and its place in playlists everywhere.
        // The player lists the tracks whose file is here (IsOnThisDevice).
        if (files is { Count: > 0 } && !_trackRepository.IsSynchronised()) PruneMissingTracks(files);

        return _trackRepository.GetAll();
    }

    // Is this track's file in this computer's music folder?
    public static bool IsOnThisDevice(MusicTrack track) =>
        File.Exists(Configuration.AppPaths.InSlot ? Configuration.AppPaths.File(track.FilePath) : Path.Combine(AppContext.BaseDirectory, track.FilePath));

    // Removes DB rows whose FilePath no longer exists under music/. The scanner only ever
    // *adds* rows, so a file deleted from disk would otherwise linger forever.
    private void PruneMissingTracks(IReadOnlyList<string> files)
    {
        var present = new HashSet<string>(
            files
                .Select(f => Path.Combine("music", UnderMusic(f)))
                .Select(p => p.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase);

        foreach (var track in _trackRepository.GetAll())
        {
            var rel = track.FilePath.Replace('\\', '/');
            if (!present.Contains(rel))
            {
                _trackRepository.Delete(track.Id);
            }
        }
    }

    // The audio formats the library takes: the downloader's mp3, and m4a (AAC, e.g. an iTunes collection copied in),
    // which the WPF player and Android both play.
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a" };

    private static IEnumerable<string> AudioFiles() =>
        Directory.EnumerateFiles(MusicFolder, "*", SearchOption.AllDirectories)
            .Where(f => AudioExtensions.Contains(Path.GetExtension(f)));

    // Path of a file/folder found under MusicFolder, relative to it. Directory.EnumerateFiles returns paths that start
    // with the folder string it was given, so the prefix is simply cut off: Path.GetRelativePath resolved both paths on
    // disk on every call (thousands of file-system queries per scan when the path holds a short "XXXX~1" name).
    private static string UnderMusic(string path)
    {
        var root = MusicFolder;
        if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            var rest = path[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return rest.Length == 0 ? "." : rest;
        }
        return Path.GetRelativePath(root, path);
    }

    // The immediate parent folder under music/ is the album; files loose in music/ have none.
    private static string AlbumFromPath(string fullPath)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (dir is null) return string.Empty;
        var relativeDir = UnderMusic(dir);
        if (relativeDir is "." or "") return string.Empty;
        // Use the top-level subfolder name (music/<album>/...).
        return relativeDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
    }
}
