using Rewound.Core.Counting;
using Rewound.Core.Storage;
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
            .Select(g => (g.MaxBy(x => x.plays).track, plays: g.Sum(x => x.plays))).ToList();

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
        var topArtists = WrappedBuilder.Rank(songs.GroupBy(x => ArtistKey(x.track)), g => g.Key, g => artistNames[g.Key],
            g => WrappedBuilder.Plural(g.Count(), "song") + Found(g.Key), null);
        var topAlbums = WrappedBuilder.Rank(played.Where(x => x.track.Album.Length > 0)
                .GroupBy(x => $"{TrackKey.Normalize(x.track.Album)}|{TrackKey.Normalize(WrappedBuilder.AlbumArtist(x.track))}"),
            g => g.Key, g => g.First().track.Album, g => WrappedBuilder.AlbumArtist(g.First().track), null);
        var topGenres = WrappedBuilder.Rank(songs.Where(x => x.track.Genre.Length > 0).GroupBy(x => x.track.Genre.Trim().ToLowerInvariant()),
            g => g.Key, g => g.First().track.Genre.Trim(),
            g => WrappedBuilder.Plural(g.Select(x => ArtistKey(x.track)).Distinct().Count(), "artist"), null, take: 20);

        // ---- the recorded years, each as its own Rewind counts it -------------------------------------------------
        var years = snapshots.Select(s => TimeZoneInfo.ConvertTime(s.TakenAt, o.TimeZone).Year).Distinct().Order().Select(year =>
        {
            var r = new WrappedBuilder(store).Build(new WrappedOptions { Year = year, CountSource = o.CountSource, TimeZone = o.TimeZone, Now = o.Now });
            bool allTime = r.TopListsFrom == "allTime";   // too few songs added in a first year: its lists aren't that year's
            var upTo = TimeZoneInfo.ConvertTime(end.TakenAt, o.TimeZone);
            return new RecordedYear(year, r.Mode == "firstYear", upTo.Year == year && (upTo.Month, upTo.Day) != (12, 31),
                r.Totals.Minutes, r.Totals.Plays, r.Totals.Songs, r.Totals.Artists,
                allTime ? null : r.TopSongs.FirstOrDefault(), allTime ? null : r.TopArtists.FirstOrDefault());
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
        int noGenre = songs.Count(x => x.track.Genre.Length == 0);
        if (noGenre > 0) notes.Add($"{noGenre:N0} played {(noGenre == 1 ? "song has" : "songs have")} no genre, so top genres leave {(noGenre == 1 ? "it" : "them")} out.");
        var impossible = counts.Values.Where(c => c.ImpossiblePlays > 0 && !exclusions.IsExcluded(c.TrackId)).ToList();
        if (impossible.Count > 0)
            notes.Add($"{WrappedBuilder.Plural(impossible.Sum(c => c.ImpossiblePlays), "play")} of {WrappedBuilder.Plural(impossible.Count, "song")} couldn't have fit in the time they had " +
                      "(usually a damaged file your phone skips through), so they aren't counted.");

        double minutes = played.Sum(x => x.plays * x.track.DurationMs / 60000.0);
        return new AllTimeReport
        {
            Profile = ProfileSettings.Name(store),
            GeneratedAt = o.Now,
            CountingSince = snapshots[0].TakenAt,
            UpTo = end.TakenAt,
            Totals = new Totals
            {
                Minutes = Math.Round(minutes, 1),
                Plays = (int)Math.Round(played.Sum(x => x.plays)),
                Songs = songs.Count,
                Artists = artistPlays.Count,
            },
            TopSongs = WrappedBuilder.RankSongs(songs, null),
            TopArtists = topArtists,
            TopAlbums = topAlbums,
            TopGenres = topGenres,
            Years = years,
            Finds = finds,
            MassAdditions = mass,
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
            var best = WrappedBuilder.RankSongs(songs[year].Select(x => (x.track, plays.GetValueOrDefault(x.track.Id))), null, take: 1).FirstOrDefault();
            var top = artists[year].Where(a => artistPlays.GetValueOrDefault(a) > 0)
                .OrderByDescending(a => artistPlays[a]).ThenBy(a => artistNames[a]).Take(KeepNewArtists).Select(a => artistNames[a]).ToList();
            return new YearOfFinds(year, songs[year].Count(), artists[year].Count(), top, best);
        }).ToList();
    }
}
