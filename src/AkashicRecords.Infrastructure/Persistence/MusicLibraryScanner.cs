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
            // Tracks deleted everywhere whose file could not go yet (MusicRemoval): tried again, never listed again.
            var removed = new MusicRemoval(new SqliteConnectionFactory()).Pending();
            files = AudioFiles().Where(f => !removed.Contains(Path.Combine("music", UnderMusic(f)).Replace('\\', '/'))).ToList();

            // Known tracks read once, then looked up in memory: one query per file (a fresh connection each time)
            // made every player opening cost seconds of CPU on a library of a few thousand files.
            var known = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (var track in _trackRepository.GetAll()) known.TryAdd(track.FilePath.Replace('\\', '/'), track);

            var newFiles = new List<string>();
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fullPath in files)
            {
                try
                {
                    // Store a path relative to the exe folder so the app folder stays portable.
                    var relativePath = Path.Combine("music", UnderMusic(fullPath));
                    var album = AlbumFromPath(fullPath);
                    present.Add(relativePath.Replace('\\', '/'));

                    var existing = known.GetValueOrDefault(relativePath.Replace('\\', '/'));
                    if (existing is not null)
                    {
                        // Backfill / keep the album in sync with the folder the file now lives in.
                        if (existing.Album != album) _trackRepository.UpdateAlbum(existing.Id, album);
                        continue;
                    }
                    newFiles.Add(fullPath);
                }
                catch
                {
                    // A single locked/odd file must not abort the whole scan.
                }
            }

            var relinked = RelinkMovedFiles(newFiles, known.Values.Where(t => !present.Contains(t.FilePath.Replace('\\', '/'))).ToList());

            // A new file's name (the YouTube video's) is tidied into a title and an artist (MusicTitles), helped by the
            // artists the library already has.
            var knownArtists = known.Values.Select(t => t.Artist).Where(a => a.Length > 0).Distinct().ToList();
            foreach (var fullPath in newFiles)
            {
                if (relinked.Contains(fullPath)) continue;
                try
                {
                    var relativePath = Path.Combine("music", UnderMusic(fullPath));
                    var album = AlbumFromPath(fullPath);
                    var (title, artist) = MusicTitles.Tidy(Path.GetFileNameWithoutExtension(fullPath), null, album, knownArtists);
                    _trackRepository.Add(new MusicTrack
                    {
                        FilePath = relativePath,
                        Title = title,
                        Artist = artist,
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

    // A file moved to another folder or renamed shows up as a new file while its row points at a path that is gone.
    // Before that row is pruned and a new one added (losing moods, playlists, observations, typed title/artist,
    // cover and duration), the row is moved onto the new file when the match is unambiguous: same file name, one
    // vanished row and one new file with that name. On a synchronised library the row must also be one whose file
    // was on this device with the same size (as the file sync recorded it); rows kept on other devices are never
    // taken. The row keeps its id and sync id: only FilePath/Album change, and the sync sends that as an edit.
    // Returns the new files now carried by an existing row.
    private HashSet<string> RelinkMovedFiles(List<string> newFiles, List<MusicTrack> vanished)
    {
        var relinked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (newFiles.Count == 0 || vanished.Count == 0) return relinked;

        static string NameOf(string path) => Path.GetFileName(path.Replace('\\', '/'));
        var synchronised = _trackRepository.IsSynchronised();
        var newByName = newFiles.GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var vanishedByName = vanished.GroupBy(t => NameOf(t.FilePath), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var (name, fullPath) in newByName)
        {
            if (!vanishedByName.TryGetValue(name, out var track)) continue;
            try
            {
                if (synchronised)
                {
                    var size = _trackRepository.KnownLocalFileSize(track.FilePath);
                    if (size is null || size != new FileInfo(fullPath).Length) continue;
                }
                _trackRepository.UpdatePath(track.Id, Path.Combine("music", UnderMusic(fullPath)), AlbumFromPath(fullPath));
                relinked.Add(fullPath);
            }
            catch
            {
                // Leave it to the ordinary add.
            }
        }
        return relinked;
    }

    // Is this track's file in this computer's music folder?
    public static bool IsOnThisDevice(MusicTrack track) =>
        File.Exists(Configuration.AppPaths.InSlot ? Configuration.AppPaths.File(track.FilePath) : Path.Combine(AppContext.BaseDirectory, track.FilePath));

    // True when a track without its file here is a lost file (a "ghost"), not a track kept elsewhere: the library is
    // not synchronised with the hub, and this is not a profile slot. Only then may the player offer to remove them.
    public bool MissingFilesAreGhosts() => !Configuration.AppPaths.InSlot && !_trackRepository.IsSynchronised();

    // Removes, on demand, the tracks whose file is no longer in the music folder: those the scan leaves on purpose
    // when the folder holds no audio at all (see ScanAndSync). Their moods, playlist places and observations go
    // with them. Does nothing on a synchronised library or in a slot. Returns how many were removed.
    public int RemoveMissingTracks()
    {
        if (!MissingFilesAreGhosts()) return 0;
        var missing = _trackRepository.GetAll().Where(t => !IsOnThisDevice(t)).ToList();
        foreach (var track in missing) _trackRepository.Delete(track.Id);
        return missing.Count;
    }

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
