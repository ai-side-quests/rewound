using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rewound.Core.Streaming;
using Rewound.Core.Text;

namespace Rewound.Core.Friends;

/// <summary>
/// A friend's Spotify "Download your data" (SPEC §8), the zip or the folder it unzips to, turned into a share file for
/// one year. Account data has <c>StreamingHistory_music_*.json</c> (endTime, artistName, trackName, msPlayed); extended
/// streaming history has <c>Streaming_History_Audio_*.json</c> (ts, master_metadata_*, ms_played). When both are
/// there, the extended history is used (it has albums and exact times). A play counts at 30 seconds or more; minutes
/// count all music listening. If a Wrapped file for the year lists top genres, they're used. Only these JSON files
/// are read; nothing is unpacked to disk.
/// </summary>
public static partial class SpotifyImport
{
    public const int MinPlayMs = StreamedPlay.MinMs;
    const long MaxFileBytes = 256L * 1024 * 1024;

    public sealed record Result(ShareFile File, int Streams, string Kind, IReadOnlyList<int> Years);

    /// <summary>Is <paramref name="path"/> a Spotify data download (a zip or a folder with streaming history in it)?</summary>
    public static bool Looks(string path)
    {
        if (!Directory.Exists(path) && !(File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))) return false;
        try
        {
            using var source = Source.Open(path);
            return source.Entries.Any(f => Account().IsMatch(f.Name) || Extended().IsMatch(f.Name));
        }
        catch (InvalidDataException) { return false; }
    }

    /// <param name="year">Null: the latest year with plays.</param>
    public static Result Read(string path, string name, int? year, TimeZoneInfo? tz = null, string appVersion = "")
    {
        tz ??= TimeZoneInfo.Local;
        using var source = Source.Open(path);
        var files = source.Entries;
        var (streams, isExtended) = History(files);

        var local = streams.Select(s => s with { At = TimeZoneInfo.ConvertTime(s.At, tz) }).ToList();
        var years = local.Where(s => s.Ms >= MinPlayMs).Select(s => s.At.Year).Distinct().Order().ToList();
        if (years.Count == 0) throw new InvalidDataException("That Spotify history has no songs played for 30 seconds or more.");
        int y = year ?? years[^1];
        var inYear = local.Where(s => s.At.Year == y).ToList();
        if (!inYear.Any(s => s.Ms >= MinPlayMs))
            throw new InvalidDataException($"That Spotify history has no plays in {y}. It has {string.Join(", ", years)}.");

        var genres = WrappedGenres(files, y);
        var file = Build(inYear, ShareFile.CleanName(name), y, genres, appVersion);
        return new Result(file, inYear.Count, isExtended ? "extended streaming history" : "account data", years);
    }

    /// <summary>
    /// Every music stream in the download, oldest first, and whether it's the extended history (exact times and
    /// albums, over the account's whole life) rather than account data (the past year, to the minute).
    /// </summary>
    public static (IReadOnlyList<StreamedPlay> Plays, bool Extended) ReadHistory(string path)
    {
        using var source = Source.Open(path);
        var (streams, extended) = History(source.Entries);
        // Extended downloads can hold the same stream twice, in files whose years overlap.
        IEnumerable<StreamedPlay> plays = extended ? streams.Distinct() : streams;
        return ([.. plays.OrderBy(s => s.At)], extended);
    }

    static (List<StreamedPlay> Streams, bool Extended) History(List<Entry> files)
    {
        var extended = files.Where(f => Extended().IsMatch(f.Name)).ToList();
        var account = files.Where(f => Account().IsMatch(f.Name)).ToList();
        if (extended.Count == 0 && account.Count == 0)
            throw new InvalidDataException("There's no listening history in there. Look for a zip from Spotify's \"Download your data\" with StreamingHistory files in it.");
        var streams = new List<StreamedPlay>();
        if (extended.Count > 0) foreach (var f in extended) streams.AddRange(ReadExtended(f));
        else foreach (var f in account) streams.AddRange(ReadAccount(f));
        return (streams, extended.Count > 0);
    }

    static ShareFile Build(List<StreamedPlay> s, string name, int year, List<string> genres, string appVersion)
    {
        var plays = s.Where(x => x.Ms >= MinPlayMs).ToList();
        string SongKey(StreamedPlay x) => TrackKey.Loose(x.Artist, x.Title);

        var songs = plays.GroupBy(SongKey)
            .Select(g => new ShareSong(Common(g.Select(x => x.Title)), Common(g.Select(x => x.Artist)), g.Count(), Minutes(g.Sum(x => x.Ms))))
            .OrderByDescending(x => x.Plays).ThenByDescending(x => x.Minutes).ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        var artists = plays.GroupBy(x => TrackKey.Normalize(x.Artist))
            .Select(g => new ShareArtist(Common(g.Select(x => x.Artist)), g.Count(), Minutes(g.Sum(x => x.Ms))))
            .OrderByDescending(x => x.Plays).ThenByDescending(x => x.Minutes).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var albums = plays.Where(x => !string.IsNullOrWhiteSpace(x.Album))
            .GroupBy(x => $"{TrackKey.Normalize(x.Album)}|{TrackKey.Normalize(x.Artist)}")
            .Select(g => new ShareAlbum(Common(g.Select(x => x.Album!)), Common(g.Select(x => x.Artist)), g.Count()))
            .OrderByDescending(x => x.Plays).ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

        return new ShareFile
        {
            Name = name,
            Year = year,
            Source = ShareSources.Spotify,
            Note = "From a Spotify data download.",
            AppVersion = appVersion,
            MadeAt = DateTimeOffset.Now,
            From = DateOnly.FromDateTime(s.Min(x => x.At).DateTime),
            To = DateOnly.FromDateTime(s.Max(x => x.At).DateTime),
            Totals = new ShareTotals(Minutes(s.Sum(x => x.Ms)), plays.Count, songs.Count, artists.Count),
            TopSongs = [.. songs.Take(ShareFile.MaxItems)],
            TopArtists = [.. artists.Take(ShareFile.MaxItems)],
            TopAlbums = [.. albums.Take(ShareFile.MaxItems)],
            TopGenres = [.. genres.Take(ShareFile.MaxItems).Select(g => new ShareGenre(g, 0))],
            MonthlyMinutes = [.. Enumerable.Range(1, 12).Select(m => Minutes(s.Where(x => x.At.Month == m).Sum(x => x.Ms)))],
        };
    }

    static double Minutes(long ms) => Math.Round(ms / 60000.0, 1);

    /// <summary>The spelling seen most often.</summary>
    static string Common(IEnumerable<string> names) =>
        names.GroupBy(n => n).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;

    // ------------------------------------------------------------------ the two history formats

    static IEnumerable<StreamedPlay> ReadAccount(Entry f)
    {
        using var doc = f.Json();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string? track = Str(e, "trackName"), artist = Str(e, "artistName"), end = Str(e, "endTime");
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist) || end is null) continue;
            if (!DateTime.TryParseExact(end, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at)) continue;
            yield return new StreamedPlay(new DateTimeOffset(at, TimeSpan.Zero), track.Trim(), artist.Trim(), null, Long(e, "msPlayed"));
        }
    }

    static IEnumerable<StreamedPlay> ReadExtended(Entry f)
    {
        using var doc = f.Json();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            // Podcast episodes and audiobooks have no track name: they aren't music.
            string? track = Str(e, "master_metadata_track_name"), artist = Str(e, "master_metadata_album_artist_name");
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist)) continue;
            if (!DateTimeOffset.TryParse(Str(e, "ts"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) continue;
            yield return new StreamedPlay(at, track.Trim(), artist.Trim(), Str(e, "master_metadata_album_album_name")?.Trim(), Long(e, "ms_played"));
        }
    }

    /// <summary>Top genres from a Wrapped file for the year, if there is one: any "topGenres" list of names.</summary>
    static List<string> WrappedGenres(List<Entry> files, int year)
    {
        foreach (var f in files.Where(f => f.Name.StartsWith("Wrapped", StringComparison.OrdinalIgnoreCase)
                                           && f.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && f.Name.Contains(year.ToString())))
        {
            try
            {
                using var doc = f.Json();
                var found = new List<string>();
                Find(doc.RootElement, found, 0);
                if (found.Count > 0) return [.. found.Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            catch (InvalidDataException) { }
        }
        return [];

        static void Find(JsonElement e, List<string> found, int depth)
        {
            if (depth > 8 || found.Count > 0) return;
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name.Equals("topGenres", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var g in p.Value.EnumerateArray())
                            if ((g.ValueKind == JsonValueKind.String ? g.GetString() : Str(g, "name") ?? Str(g, "genre")) is { Length: > 0 } s)
                                found.Add(s.Trim());
                        if (found.Count > 0) return;
                    }
                    Find(p.Value, found, depth + 1);
                }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var x in e.EnumerateArray()) Find(x, found, depth + 1);
        }
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? Math.Max(0, n) : 0;

    // ------------------------------------------------------------------ zip or folder

    sealed record Entry(string Name, Func<System.IO.Stream> Open, long Length)
    {
        public JsonDocument Json()
        {
            if (Length > MaxFileBytes) throw new InvalidDataException($"{Name} is too big to read.");
            using var s = Open();
            try { return JsonDocument.Parse(s, new JsonDocumentOptions { MaxDepth = 32 }); }
            catch (JsonException e) { throw new InvalidDataException($"{Name} in that download can't be read. Is it the whole download from Spotify?", e); }
        }
    }

    /// <summary>The JSON files in a folder or a zip; a zip stays open until this is disposed.</summary>
    sealed class Source : IDisposable
    {
        ZipArchive? _zip;
        public List<Entry> Entries { get; } = [];

        public static Source Open(string path)
        {
            var source = new Source();
            if (Directory.Exists(path))
            {
                foreach (var f in Directory.EnumerateFiles(path, "*.json", SearchOption.AllDirectories))
                    source.Entries.Add(new Entry(Path.GetFileName(f), () => File.OpenRead(f), new FileInfo(f).Length));
                return source;
            }
            if (!File.Exists(path)) throw new FileNotFoundException("There's no such file or folder.", path);
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose the zip from Spotify (or the folder it unzips to).");
            try { source._zip = ZipFile.OpenRead(path); }
            catch (InvalidDataException) { throw new InvalidDataException("That zip can't be opened. Is it the whole download from Spotify?"); }
            foreach (var e in source._zip.Entries)
            {
                if (!e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                var entry = e;
                source.Entries.Add(new Entry(e.Name, () => entry.Open(), e.Length));
            }
            return source;
        }

        public void Dispose() => _zip?.Dispose();
    }

    [GeneratedRegex(@"^StreamingHistory(_music_)?\d+\.json$", RegexOptions.IgnoreCase)]
    private static partial Regex Account();

    [GeneratedRegex(@"^(Streaming_History_Audio_.*|endsong_\d+)\.json$", RegexOptions.IgnoreCase)]
    private static partial Regex Extended();
}
