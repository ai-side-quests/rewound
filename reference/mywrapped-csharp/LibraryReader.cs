using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MyWrapped;

/// <summary>Reads the "iTunes Library.xml" / "iTunes Music Library.xml" property list.</summary>
public static class LibraryReader
{
    public static Snapshot Read(string path, DateTime takenLocal)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        XDocument doc;
        // iTunes may be rewriting the file; allow shared read and retry briefly.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var xr = XmlReader.Create(fs, settings);
                doc = XDocument.Load(xr);
                break;
            }
            catch (Exception ex) when (attempt < 4 && (ex is IOException || ex is XmlException))
            {
                Thread.Sleep(1500);
            }
        }

        var rootDict = doc.Root?.Element("dict")
            ?? throw new InvalidDataException("This doesn't look like an iTunes library XML file (no top-level <dict>).");

        var top = ToDict(rootDict);
        if (!top.TryGetValue("Tracks", out var tracksEl))
            throw new InvalidDataException("The library file has no Tracks section.");

        var snap = new Snapshot { TakenLocal = takenLocal, Source = path };

        foreach (var (_, trackEl) in Pairs(tracksEl))
        {
            if (trackEl.Name.LocalName != "dict") continue;
            var d = ToDict(trackEl);

            // Music only: skip podcasts, video, audiobooks, voice memos, radio streams.
            if (IsTrue(d, "Podcast") || IsTrue(d, "Movie") || IsTrue(d, "TV Show") || IsTrue(d, "Has Video")
                || IsTrue(d, "Music Video") || IsTrue(d, "Voice Memo") || IsTrue(d, "iTunesU")) continue;

            var kind = Str(d, "Kind");
            var genre = Str(d, "Genre");
            if (kind.Contains("book", StringComparison.OrdinalIgnoreCase)
                || kind.Contains("audible", StringComparison.OrdinalIgnoreCase)
                || kind.Contains("stream", StringComparison.OrdinalIgnoreCase)
                || genre.Equals("Audiobooks", StringComparison.OrdinalIgnoreCase)
                || genre.Equals("Podcast", StringComparison.OrdinalIgnoreCase)
                || genre.Equals("Voice Memo", StringComparison.OrdinalIgnoreCase)) continue;

            long duration = Long(d, "Total Time");
            if (duration <= 0) continue;

            var t = new TrackInfo
            {
                Id = Str(d, "Persistent ID"),
                Name = Str(d, "Name"),
                Artist = Str(d, "Artist"),
                AlbumArtist = Str(d, "Album Artist"),
                Album = Str(d, "Album"),
                Genre = genre,
                Plays = (int)Math.Clamp(Long(d, "Play Count"), 0, int.MaxValue),
                DurationMs = duration,
                LastPlayed = Date(d, "Play Date UTC"),
                DateAdded = Date(d, "Date Added"),
            };
            if (string.IsNullOrWhiteSpace(t.Name)) continue;
            if (string.IsNullOrEmpty(t.Id)) t.Id = "k:" + t.CompositeKey;
            snap.Tracks.Add(t);
        }

        return snap;
    }

    // ---- plist helpers ----------------------------------------------------

    /// <summary>A plist dict is a flat run of &lt;key&gt; then value element.</summary>
    static IEnumerable<(string key, XElement value)> Pairs(XElement dict)
    {
        string? key = null;
        foreach (var el in dict.Elements())
        {
            if (el.Name.LocalName == "key") { key = el.Value; continue; }
            if (key != null) { yield return (key, el); key = null; }
        }
    }

    static Dictionary<string, XElement> ToDict(XElement dict)
    {
        var d = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var (k, v) in Pairs(dict)) d[k] = v;
        return d;
    }

    static bool IsTrue(Dictionary<string, XElement> d, string k) =>
        d.TryGetValue(k, out var v) && v.Name.LocalName == "true";

    static string Str(Dictionary<string, XElement> d, string k) =>
        d.TryGetValue(k, out var v) ? v.Value : "";

    static long Long(Dictionary<string, XElement> d, string k) =>
        d.TryGetValue(k, out var v) && long.TryParse(v.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    static DateTime? Date(Dictionary<string, XElement> d, string k)
    {
        if (!d.TryGetValue(k, out var v)) return null;
        if (DateTime.TryParse(v.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return utc.ToLocalTime();
        return null;
    }
}

public static class LibraryLocator
{
    static readonly string[] XmlNames = { "iTunes Library.xml", "iTunes Music Library.xml", "Library.xml" };

    /// <summary>Apple Music for Windows' database first, then an iTunes XML.</summary>
    public static string? Find()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var musicRoots = new[] { music, Path.Combine(home, "Music"), Path.Combine(home, "OneDrive", "Music") }
            .Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // 1. Apple Music for Windows
        var dbs = new List<string>();
        foreach (var root in musicRoots)
            dbs.Add(Path.Combine(root, "Apple Music", "Apple Music Library.musiclibrary", "Library.musicdb"));
        try
        {
            var pkgs = Path.Combine(local, "Packages");
            if (Directory.Exists(pkgs))
                foreach (var pkg in Directory.GetDirectories(pkgs, "AppleInc.AppleMusicWin_*"))
                    dbs.AddRange(Directory.EnumerateFiles(pkg, "Library.musicdb",
                        new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }));
        }
        catch (Exception) { /* best effort */ }

        var db = dbs.Where(File.Exists).OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
        if (db != null) return db;

        // 2. iTunes "Share Library XML" file
        return musicRoots
            .SelectMany(r => new[] { Path.Combine(r, "iTunes"), r })
            .SelectMany(dir => XmlNames.Select(f => Path.Combine(dir, f)))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTime)
            .FirstOrDefault();
    }

    public static void PrintNotFound(string? tried)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine(tried is null ? "Couldn't find your music library." : $"Library file not found: {tried}");
        Console.ResetColor();
        Console.WriteLine();
        Console.WriteLine("Apple Music for Windows keeps it at:");
        Console.WriteLine("  Music\\Apple Music\\Apple Music Library.musiclibrary\\Library.musicdb");
        Console.WriteLine("iTunes: Edit > Preferences > Advanced > \"Share iTunes Library XML with other applications\".");
        Console.WriteLine();
        Console.WriteLine("Point MyWrapped at it once (it's remembered):");
        Console.WriteLine("  MyWrapped --library \"D:\\Path\\To\\Library.musicdb\"");
    }
}
