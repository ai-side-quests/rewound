using Rewound.Device;

namespace Rewound.Core.Library;

/// <summary>
/// Reads iTunes' shared library XML ("Share iTunes Library XML with other applications", NOTES §6).
/// The fallback when iTunes isn't running: it may be a few minutes behind, because iTunes rewrites it after changes.
/// </summary>
public static class ITunesXmlReader
{
    static readonly string[] FileNames = ["iTunes Music Library.xml", "iTunes Library.xml"];

    /// <summary>Looks for the XML in the usual places, including a Music folder on another drive.</summary>
    public static string? Find(IEnumerable<string>? extraFolders = null)
    {
        var folders = new List<string>();
        if (extraFolders != null) folders.AddRange(extraFolders);
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (!string.IsNullOrEmpty(music)) folders.Add(Path.Combine(music, "iTunes"));
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music", "iTunes"));
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            folders.Add(Path.Combine(drive.RootDirectory.FullName, "Music", "iTunes"));

        return folders.Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(f => FileNames.Select(n => Path.Combine(f, n)))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    public static LibraryRead Read(string path)
    {
        byte[] bytes = ReadShared(path);
        var top = Plist.ParseDict(bytes);
        var readAt = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

        if (top.GetValueOrDefault("Tracks") is not Dictionary<string, object> trackDict)
            throw new InvalidDataException("The iTunes library file has no Tracks section.");

        var tracks = new List<LibraryTrack>();
        var idByTrackId = new Dictionary<string, string>();
        foreach (var (key, value) in trackDict)
        {
            if (value is not Dictionary<string, object> d) continue;
            var pid = (Str(d, "Persistent ID")).ToUpperInvariant();
            if (pid.Length == 0) continue;
            idByTrackId[key] = pid;
            if (!IsMusic(d)) continue;

            tracks.Add(new LibraryTrack
            {
                Source = LibrarySource.ITunes,
                ITunesPid = pid,
                Title = Str(d, "Name"),
                Artist = Str(d, "Artist"),
                Album = Str(d, "Album"),
                AlbumArtist = Str(d, "Album Artist"),
                Genre = Str(d, "Genre"),
                DurationMs = Long(d, "Total Time"),
                Plays = (int)Math.Clamp(Long(d, "Play Count"), 0, int.MaxValue),
                Skips = (int)Math.Clamp(Long(d, "Skip Count"), 0, int.MaxValue),
                Rating = d.ContainsKey("Rating") && !d.ContainsKey("Rating Computed") ? (int)Math.Clamp(Long(d, "Rating"), 0, 100) : null,
                LastPlayed = Date(d, "Play Date UTC"),
                DateAdded = Date(d, "Date Added"),
                HasLocalFile = Str(d, "Location").StartsWith("file:", StringComparison.OrdinalIgnoreCase),
                Location = FilePath(Str(d, "Location")),
                IsCloudOnly = Str(d, "Track Type") == "Remote",
            });
        }

        var playlists = new List<LibraryPlaylist>();
        var musicIds = tracks.Select(t => t.ITunesPid!).ToHashSet();
        if (top.GetValueOrDefault("Playlists") is List<object> lists)
        {
            foreach (var p in lists.OfType<Dictionary<string, object>>())
            {
                // Skip the library itself, built-in lists (Music, Movies, Purchased...), folders, smart and hidden lists.
                if (p.ContainsKey("Master") || p.ContainsKey("Distinguished Kind") || p.ContainsKey("Folder")
                    || p.ContainsKey("Smart Info") || p.ContainsKey("Smart Criteria") || p.GetValueOrDefault("Visible") is false) continue;
                var name = Str(p, "Name");
                if (name.Length == 0) continue;
                var items = (p.GetValueOrDefault("Playlist Items") as List<object> ?? [])
                    .OfType<Dictionary<string, object>>()
                    .Select(i => Convert.ToString(i.GetValueOrDefault("Track ID")) ?? "")
                    .Select(id => idByTrackId.GetValueOrDefault(id))
                    .Where(id => id != null && musicIds.Contains(id))
                    .Select(id => id!)
                    .ToList();
                playlists.Add(new LibraryPlaylist(name, Str(p, "Playlist Persistent ID").ToUpperInvariant(), items));
            }
        }

        return new LibraryRead(LibrarySource.ITunes, readAt, tracks, playlists, path);
    }

    /// <summary>Music only: no podcasts, video, audiobooks, voice memos or radio streams.</summary>
    static bool IsMusic(Dictionary<string, object> d)
    {
        foreach (var flag in new[] { "Podcast", "Movie", "TV Show", "Has Video", "Music Video", "Voice Memo", "iTunesU" })
            if (d.GetValueOrDefault(flag) is true) return false;
        var kind = Str(d, "Kind");
        var genre = Str(d, "Genre");
        if (kind.Contains("book", StringComparison.OrdinalIgnoreCase) || kind.Contains("audible", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("stream", StringComparison.OrdinalIgnoreCase)
            || genre is "Audiobooks" or "Podcast" or "Voice Memo") return false;
        if (Str(d, "Track Type") == "URL") return false;
        return Long(d, "Total Time") > 0 && Str(d, "Name").Length > 0;
    }

    /// <summary>iTunes may be rewriting the file: open it shared and retry briefly.</summary>
    static byte[] ReadShared(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                return ms.ToArray();
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(1500);
            }
        }
    }

    /// <summary>
    /// A Location URL as a Windows path: file://localhost/D:/Music/a%20b.mp3 is D:\Music\a b.mp3, and
    /// file:///D:/Music/x.mp3 is D:\Music\x.mp3, and file://server/share/x.mp3 is \\server\share\x.mp3.
    /// Null for anything that isn't a file URL.
    /// </summary>
    public static string? FilePath(string location)
    {
        const string Scheme = "file://", Local = "localhost/";
        if (!location.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        string rest = location[Scheme.Length..];
        if (rest.StartsWith(Local, StringComparison.OrdinalIgnoreCase)) rest = rest[Local.Length..];
        rest = Uri.UnescapeDataString(rest).Replace('/', '\\');
        if (rest.Length > 2 && rest[0] == '\\' && rest[2] == ':') rest = rest[1..];   // file:///D:/...
        if (rest.Length == 0) return null;
        return rest.Length > 1 && rest[1] == ':' ? rest : @"\\" + rest;
    }

    static string Str(Dictionary<string, object> d, string k) => (d.GetValueOrDefault(k) as string ?? "").Trim();

    static long Long(Dictionary<string, object> d, string k) => d.GetValueOrDefault(k) switch
    {
        long l => l,
        double x => (long)x,
        _ => 0,
    };

    static DateTimeOffset? Date(Dictionary<string, object> d, string k) =>
        d.GetValueOrDefault(k) is DateTime t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;
}
