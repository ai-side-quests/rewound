using Rewound.Core.Counting;
using Rewound.Core.Storage;
using Rewound.Core.Streaming;
using Rewound.Core.Text;

namespace Rewound.Core.Wrapped;

public sealed class AllTimeOptions
{
    public CountSource CountSource { get; init; } = CountSource.Max;
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;
    public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;
}

/// <summary>Builds the all-time view (SPEC §7.11) from every snapshot.</summary>
public sealed class AllTimeBuilder(RewoundStore store)
{
    /// <summary>
    /// This many songs by this many artists added on one day didn't get found that day: the library was moved or
    /// imported. Buying a few albums is many songs by few artists.
    /// </summary>
    public const int MassAdditionSongs = 50, MassAdditionArtists = 20;
    const int KeepNewArtists = 5;

    public AllTimeReport Build(AllTimeOptions o)
    {
        var snapshots = store.Snapshots();
        if (snapshots.Count == 0) throw new InvalidOperationException("There are no snapshots yet. Take one first.");
        var end = snapshots[^1];
        var tracks = store.Tracks().ToDictionary(t => t.Id);
        var exclusions = Exclusions.Resolve(store, tracks);
        var counts = PlayCounter.CountAll(snapshots, store.Observations(), tracks.ToDictionary(kv => kv.Key, kv => kv.Value.Owned), o.CountSource,
            tracks.ToDictionary(kv => kv.Key, kv => kv.Value.DurationMs));
        var library = tracks.Values.Where(t => !exclusions.IsExcluded(t.Id)).ToList();

        // ---- plays -----------------------------------------------------------------------------------------------
        var plays = AllTimePlays(library, counts, snapshots, end);
        var played = library.Select(t => (track: t, plays: plays.GetValueOrDefault(t.Id))).Where(x => x.plays > 0).ToList();
        // One row per song, with all its copies' plays, shown as the copy played most.
        var songs = played.GroupBy(x => SongKey(x.track))
            .Select(g => new Listened(g.MaxBy(x => x.plays).track, g.Sum(x => x.plays), g.Sum(x => x.plays * x.track.DurationMs / 60000.0))).ToList();
        double minutes = songs.Sum(x => x.Minutes);

        // ---- streamed plays: every one there is, for the totals and top lists -------------------------------------
        var streaming = new List<StreamedPart>();
        var copies = played.Select(x => Listened.InFull(x.track, x.plays)).ToList();   // for albums: each copy on its own
        var (streams, holidayPlays) = StreamingHistory.Counted(store);
        if (streams.Count > 0)
        {
            var found = new StreamedSongs(tracks, exclusions, t => plays.GetValueOrDefault(t.Id));
            var bySong = new Dictionary<long, Listened>();
            var byService = new Dictionary<string, (double Minutes, int Plays)>();
            foreach (var (service, s) in streams)
            {
                if (found.Track(s.Title, s.Artist, s.Album) is not { } track) continue;
                int play = s.Counts ? 1 : 0;
                var song = bySong.GetValueOrDefault(track.Id);
                bySong[track.Id] = new Listened(track, song.Plays + play, song.Minutes + s.Minutes);
                var part = byService.GetValueOrDefault(service);
                byService[service] = (part.Minutes + s.Minutes, part.Plays + play);
            }
            minutes += bySong.Values.Sum(x => x.Minutes);
            copies.AddRange(bySong.Values.Where(x => x.Plays > 0));
            songs = songs.Concat(bySong.Values).GroupBy(x => x.Track.Id > 0 ? SongKey(x.Track) : x.Track.Key)
                .Select(g => new Listened(g.First().Track, g.Sum(x => x.Plays), g.Sum(x => x.Minutes))).Where(x => x.Plays > 0).ToList();
            var upTo = store.StreamedServices().ToDictionary(s => s.Service, s => s.Last);
            streaming.AddRange(byService.Where(p => p.Value.Plays > 0).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p =>
                new StreamedPart(p.Key, Math.Round(p.Value.Minutes, 1), p.Value.Plays, upTo[p.Key]) { HolidayPlays = holidayPlays.GetValueOrDefault(p.Key) }));
        }

        // ---- when it was found -----------------------------------------------------------------------------------
        DateOnly Day(TrackRow t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t.Owned!.Value, o.TimeZone).DateTime);
        var dated = library.Where(t => t.Owned != null).Select(t => (track: t, day: Day(t))).ToList();
        var mass = dated.GroupBy(x => x.day)
            .Where(g => g.Count() >= MassAdditionSongs && g.Select(x => ArtistKey(x.track)).Distinct().Count() >= MassAdditionArtists)
            .Select(g => new MassAddition(g.Key, g.Count())).OrderBy(m => m.Date).ToList();
        var massDays = mass.Select(m => m.Date).ToHashSet();
        // An artist is found with their first song. If that one came in a mass addition, the real day isn't known.
        var artistFound = dated.GroupBy(x => ArtistKey(x.track)).ToDictionary(g => g.Key, g => g.Min(x => x.day));

        var artistPlays = played.GroupBy(x => ArtistKey(x.track)).ToDictionary(g => g.Key, g => g.Sum(x => x.plays));
        var artistNames = library.GroupBy(ArtistKey).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Owned ?? DateTimeOffset.MaxValue).First().DisplayArtist);
        var finds = Finds(dated.Where(x => !massDays.Contains(x.day)).ToList(), artistFound, massDays, plays, artistPlays, artistNames,
            thisYear: TimeZoneInfo.ConvertTime(end.TakenAt, o.TimeZone).Year);

        string Found(string artist) =>
            !artistFound.TryGetValue(artist, out var day) ? ""
            : massDays.Contains(day) ? $" · since {day.Year} or before"
            : $" · found in {day.Year}";

        // ---- the lists --------------------------------------------------------------------------------------------
        var topArtists = WrappedBuilder.Rank(songs.GroupBy(x => ArtistKey(x.Track)), g => g.Key, g => artistNames.GetValueOrDefault(g.Key) ?? g.First().Track.DisplayArtist,
            g => WrappedBuilder.Plural(g.Count(), "song") + Found(g.Key), null);
        var topAlbums = WrappedBuilder.Rank(copies.Where(x => x.Track.Album.Length > 0)
                .GroupBy(x => $"{TrackKey.Normalize(x.Track.Album)}|{TrackKey.Normalize(WrappedBuilder.AlbumArtist(x.Track))}"),
            g => g.Key, g => g.First().Track.Album, g => WrappedBuilder.AlbumArtist(g.First().Track), null);
        var topGenres = WrappedBuilder.Rank(songs.Where(x => x.Track.Genre.Length > 0).GroupBy(x => x.Track.Genre.Trim().ToLowerInvariant()),
            g => g.Key, g => g.First().Track.Genre.Trim(),
            g => WrappedBuilder.Plural(g.Select(x => ArtistKey(x.Track)).Distinct().Count(), "artist"), null, take: 20);

        // ---- the recorded years, each as its own Rewind counts it -------------------------------------------------
        var years = snapshots.Select(s => TimeZoneInfo.ConvertTime(s.TakenAt, o.TimeZone).Year).Distinct().Order().Select(year =>
        {
            var r = new WrappedBuilder(store).Build(new WrappedOptions { Year = year, CountSource = o.CountSource, TimeZone = o.TimeZone, Now = o.Now });
            bool allTime = r.TopListsFrom == "allTime";   // too few songs added in a first year: its lists aren't that year's
            var upTo = TimeZoneInfo.ConvertTime(end.TakenAt, o.TimeZone);
            return new RecordedYear(year, r.Mode == "firstYear", upTo.Year == year && (upTo.Month, upTo.Day) != (12, 31),
                r.Totals.Minutes, r.Totals.Plays, r.Totals.Songs, r.Totals.Artists,
                allTime ? null : r.TopSongs.FirstOrDefault(), allTime ? null : r.TopArtists.FirstOrDefault()) { Streamed = r.Streaming.Count > 0 };
        }).ToList();

        // ---- footnotes ---------------------------------------------------------------------------------------------
        var notes = new List<string>
        {
            $"These are all the plays your iPhone's and iTunes' own counters remember. The ones from before Rewound's first snapshot ({TimeZoneInfo.ConvertTime(snapshots[0].TakenAt, o.TimeZone):MM/dd/yyyy}) are in here too, but there's no telling which year they were in.",
        };
        if (mass.Count > 0)
            notes.Add($"{mass.Sum(m => m.Songs):N0} songs were added to your library in bulk ({WrappedBuilder.Join(mass.Select(m => $"{m.Songs:N0} on {m.Date:MM/dd/yyyy}").ToList())}), " +
                      "as when a library moves to another computer, so when you found them isn't known and the discovery pages leave them out.");
        int noDate = library.Count - dated.Count;
        if (noDate > 0) notes.Add($"{WrappedBuilder.Plural(noDate, "song")} {(noDate == 1 ? "has" : "have")} no added date, so the discovery pages leave {(noDate == 1 ? "it" : "them")} out.");
        foreach (var s in streaming)
            notes.Add($"{s.Service} adds {s.Plays:N0} plays and {s.Minutes:N0} minutes, from your data download (it goes up to {TimeZoneInfo.ConvertTime(s.UpTo, o.TimeZone):MM/dd/yyyy}).{WrappedBuilder.HolidaysOut(s)} " +
                      "When you found your music is about your library only.");
        int noGenre = songs.Count(x => x.Track.Genre.Length == 0);
        if (noGenre > 0) notes.Add($"{noGenre:N0} played {(noGenre == 1 ? "song has" : "songs have")} no genre, so top genres leave {(noGenre == 1 ? "it" : "them")} out.{WrappedBuilder.StreamedGenres(streaming)}");
        var impossible = counts.Values.Where(c => c.ImpossiblePlays > 0 && !exclusions.IsExcluded(c.TrackId)).ToList();
        if (impossible.Count > 0)
            notes.Add($"{WrappedBuilder.Plural(impossible.Sum(c => c.ImpossiblePlays), "play")} of {WrappedBuilder.Plural(impossible.Count, "song")} couldn't have fit in the time they had " +
                      "(usually a damaged file your phone skips through), so they aren't counted.");

        return new AllTimeReport
        {
            Profile = ProfileSettings.Name(store),
            GeneratedAt = o.Now,
            CountingSince = snapshots[0].TakenAt,
            UpTo = end.TakenAt,
            Totals = new Totals
            {
                Minutes = Math.Round(minutes, 1),
                Plays = (int)Math.Round(songs.Sum(x => x.Plays)),
                Songs = songs.Count,
                Artists = songs.Select(x => ArtistKey(x.Track)).Distinct().Count(),
            },
            TopSongs = WrappedBuilder.RankSongs(songs, null),
            TopArtists = topArtists,
            TopAlbums = topAlbums,
            TopGenres = topGenres,
            Years = years,
            Finds = finds,
            MassAdditions = mass,
            Streaming = streaming,
            LeftOut = exclusions.Names.ToList(),
            LeftOutSongs = exclusions.TrackIds.Count,
            Notes = notes,
        };
    }

    static string ArtistKey(TrackRow t) => TrackKey.Normalize(t.DisplayArtist);
    static string SongKey(TrackRow t) => TrackKey.Loose(t.Artist, t.Title);

    /// <summary>
    /// All-time plays per track. When a song has several copies and one took over another's count (bought again), the
    /// copied plays are in both counts: they're counted once, on the copy that was played. Copied plays from a copy
    /// Rewound never saw stay, so nothing listened to is lost.
    /// </summary>
    static Dictionary<long, double> AllTimePlays(List<TrackRow> library, Dictionary<long, TrackCount> counts, List<SnapshotRow> snapshots, SnapshotRow end)
    {
        var result = new Dictionary<long, double>();
        foreach (var copies in library.Where(t => counts.ContainsKey(t.Id)).GroupBy(SongKey))
        {
            var each = copies.Select(t => (t.Id, all: counts[t.Id].AllTimePlaysAsOf(snapshots, end.TakenAt),
                own: counts[t.Id].PlaysSinceOwnedAsOf(snapshots, end.TakenAt))).ToList();
            int own = each.Sum(x => x.own);
            var fullest = each.MaxBy(x => x.all);
            foreach (var x in each) result[x.Id] = x.own + (x.Id == fullest.Id ? Math.Max(0, fullest.all - own) : 0);
        }
        return result;
    }

    static List<YearOfFinds> Finds(List<(TrackRow track, DateOnly day)> found, Dictionary<string, DateOnly> artistFound, HashSet<DateOnly> massDays,
        Dictionary<long, double> plays, Dictionary<string, double> artistPlays, Dictionary<string, string> artistNames, int thisYear)
    {
        if (found.Count == 0) return [];
        var songs = found.ToLookup(x => x.day.Year);
        var artists = artistFound.Where(a => !massDays.Contains(a.Value)).ToLookup(a => a.Value.Year, a => a.Key);
        int first = found.Min(x => x.day.Year), last = Math.Max(thisYear, found.Max(x => x.day.Year));
        return Enumerable.Range(first, last - first + 1).Select(year =>
        {
            var best = WrappedBuilder.RankSongs(songs[year].Select(x => Listened.InFull(x.track, plays.GetValueOrDefault(x.track.Id))), null, take: 1).FirstOrDefault();
            var top = artists[year].Where(a => artistPlays.GetValueOrDefault(a) > 0)
                .OrderByDescending(a => artistPlays[a]).ThenBy(a => artistNames[a]).Take(KeepNewArtists).Select(a => artistNames[a]).ToList();
            return new YearOfFinds(year, songs[year].Count(), artists[year].Count(), top, best);
        }).ToList();
    }
}
