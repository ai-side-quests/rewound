using System.Text.Json;
using Rewound.Core.Counting;
using Rewound.Core.Storage;
using Rewound.Core.Streaming;
using Rewound.Core.Text;

namespace Rewound.Core.Wrapped;

public sealed class WrappedOptions
{
    public required int Year { get; init; }
    /// <summary>The snapshot to end at. Default: the latest one (or, for a past year, the one nearest the next New Year's).</summary>
    public long? EndSnapshotId { get; init; }
    public CountSource CountSource { get; init; } = CountSource.Max;
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;
    public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;
    /// <summary>Count the user's streamed plays too, if there are any and they're switched on. Rewound playlists don't: iTunes can't hold those songs.</summary>
    public bool IncludeStreaming { get; init; } = true;
}

/// <summary>A song's plays, and the time they took: its length for each play in the library, the time listened for a stream.</summary>
internal readonly record struct Listened(TrackRow Track, double Plays, double Minutes)
{
    public static Listened InFull(TrackRow track, double plays) => new(track, plays, plays * track.DurationMs / 60000.0);
}

/// <summary>Builds the year's Rewind from the snapshots (SPEC §6 periods, §7 sections).</summary>
public sealed class WrappedBuilder(RewoundStore store)
{
    public const int Keep = 50;
    /// <summary>SPEC §6: a snapshot within this many days of New Year's Day starts (or ends) a year.</summary>
    public const int NewYearWindowDays = 45;
    /// <summary>SPEC §6: monthly numbers are "estimated" when snapshots are further apart than this.</summary>
    public const double EstimatedGapDays = 10;
    const int ObsessedMinDays = 14, ObsessedMinPlays = 10;
    /// <summary>The song lists Rewound playlists are made from (SPEC §7) keep this many.</summary>
    public const int PlaylistKeep = 25;
    /// <summary>Forgotten favorites: at least this many all-time plays, none in the last six months.</summary>
    const int ForgottenMinPlays = 10, ForgottenMonths = 6;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public WrappedReport Build(WrappedOptions o)
    {
        var snapshots = store.Snapshots();
        if (snapshots.Count == 0) throw new InvalidOperationException("There are no snapshots yet. Take one first.");
        var tracks = store.Tracks().ToDictionary(t => t.Id);
        var observations = store.Observations();
        var exclusions = Exclusions.Resolve(store, tracks);
        var counts = PlayCounter.CountAll(snapshots, observations, tracks.ToDictionary(kv => kv.Key, kv => kv.Value.Owned), o.CountSource,
            tracks.ToDictionary(kv => kv.Key, kv => kv.Value.DurationMs));

        // ---- the period ----------------------------------------------------------------------------------------
        var tz = o.TimeZone;
        var jan1 = Local(tz, o.Year, 1, 1);
        var nextJan1 = Local(tz, o.Year + 1, 1, 1);

        SnapshotRow end;
        if (o.EndSnapshotId is { } endId)
            end = snapshots.FirstOrDefault(s => s.Id == endId) ?? throw new ArgumentException($"There's no snapshot #{endId}.");
        else if (snapshots[^1].TakenAt >= nextJan1.AddDays(NewYearWindowDays))
            end = NearestNewYear(snapshots, nextJan1) ?? snapshots.Last(s => s.TakenAt < nextJan1);
        else
            end = snapshots[^1];
        if (end.TakenAt < jan1.AddDays(-NewYearWindowDays))
            throw new InvalidOperationException($"There are no snapshots from {o.Year} yet.");

        var start = NearestNewYear(snapshots, jan1, before: end.TakenAt);
        bool firstYear = start is null;
        var from = firstYear ? jan1 : start!.TakenAt;
        var to = firstYear ? Min(end.TakenAt, nextJan1) : end.TakenAt;

        bool IsNewThisYear(TrackRow t) => t.Owned is { } owned && owned >= jan1 && owned < nextJan1;

        // ---- plays per song in the period, spread over days --------------------------------------------------
        var perTrack = new Dictionary<long, Tally>();
        bool anyEstimated = false;
        foreach (var (trackId, count) in counts)
        {
            if (exclusions.IsExcluded(trackId) || !tracks.TryGetValue(trackId, out var track)) continue;
            bool exact = IsNewThisYear(track);
            foreach (var iv in count.Intervals)
            {
                // Year mode: plays between snapshots, and new songs' plays. First-year mode: only songs added this year,
                // whose every play happened this year, including the plays from before Rewound first saw them.
                bool use = firstYear ? exact : iv.Kind != IntervalKind.Backfill;
                if (!use) continue;
                var share = Spread(iv, from, to, tz);
                if (share.Count == 0) continue;
                var tally = perTrack.TryGetValue(trackId, out var tl) ? tl : perTrack[trackId] = new Tally(track);
                bool estimated = iv.Kind == IntervalKind.Backfill || iv.Days > EstimatedGapDays;
                anyEstimated |= estimated;
                foreach (var (day, fraction) in share)
                {
                    tally.Skips += iv.Skips * fraction;
                    // A start snapshot from late December (or an end in early January) belongs to this year's first (last) month.
                    var inYear = day.Year < o.Year ? new DateOnly(o.Year, 1, 1) : day.Year > o.Year ? new DateOnly(o.Year, 12, 31) : day;
                    tally.Add(inYear, Listened.InFull(track, iv.Plays * fraction), estimated);
                }
            }
        }
        var played = perTrack.Values.Where(t => t.Plays >= 0.5).ToList();

        // ---- streamed plays: exact dates, added to the library's for the totals, top lists and calendar --------
        // "heard" has everything that adds minutes; "all" is the songs with a play. Without streaming both are "played".
        var (heard, streaming) = o.IncludeStreaming && StreamingHistory.IsOn(store)
            ? AddStreams(played, jan1, o.EndSnapshotId is null ? nextJan1 : Min(end.TakenAt, nextJan1), tracks, exclusions, tz)
            : (played, []);
        var all = heard.Where(t => t.Plays >= 0.5).ToList();

        // ---- last year, for ▲/▼/NEW and the minutes change ---------------------------------------------------
        var previous = store.FinalizedReport(o.Year - 1) is { } row ? JsonSerializer.Deserialize<WrappedReport>(row.Json, Json) : null;

        // ---- headline lists -------------------------------------------------------------------------------------
        var lastPlayed = LastPlayedAt(observations, snapshots, end);
        List<RankedItem>? allTimeFavorites = null;
        double? olderMinutes = null;
        string listsFrom = firstYear ? "exact" : "year";
        List<Listened> source = all.Select(t => t.Total).ToList();

        if (firstYear)
        {
            var older = counts.Values
                .Where(c => !exclusions.IsExcluded(c.TrackId) && tracks.TryGetValue(c.TrackId, out var t) && !IsNewThisYear(t)
                            && lastPlayed.GetValueOrDefault(c.TrackId) is { } lp && lp >= jan1 && lp < nextJan1)
                .Select(c => Listened.InFull(tracks[c.TrackId], c.AllTimePlaysAsOf(snapshots, end.TakenAt)))
                .Where(x => x.Plays > 0)
                .ToList();
            allTimeFavorites = RankSongs(older, previous: null);
            olderMinutes = Math.Round(older.Sum(x => x.Minutes), 1);
            // SPEC §6: songs added this year (and streamed ones) lead the headline lists whenever they fill them.
            if (all.Count < 10)
            {
                listsFrom = "allTime";
                source = older;
            }
        }

        var topSongs = RankSongs(source, previous?.TopSongs);
        var topArtists = Rank(source.GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist)),
            g => g.Key, g => g.First().Track.DisplayArtist, g => Plural(g.Count(), "song"), previous?.TopArtists);
        var topAlbums = Rank(source.Where(x => x.Track.Album.Length > 0)
                .GroupBy(x => $"{TrackKey.Normalize(x.Track.Album)}|{TrackKey.Normalize(AlbumArtist(x.Track))}"),
            g => g.Key, g => g.First().Track.Album, g => AlbumArtist(g.First().Track), previous?.TopAlbums);
        var topGenres = Rank(source.Where(x => x.Track.Genre.Length > 0).GroupBy(x => x.Track.Genre.Trim().ToLowerInvariant()),
            g => g.Key, g => g.First().Track.Genre.Trim(),
            g => Plural(g.Select(x => TrackKey.Normalize(x.Track.DisplayArtist)).Distinct().Count(), "artist"), previous?.TopGenres, take: 20);

        // ---- totals ---------------------------------------------------------------------------------------------
        double minutes = heard.Sum(t => t.Minutes);
        // With a service added or dropped since last year, the two years' minutes don't count the same things.
        bool comparable = previous != null && previous.Streaming.Select(s => s.Service).Order().SequenceEqual(streaming.Select(s => s.Service).Order());
        var totals = new Totals
        {
            Minutes = Math.Round(minutes, 1),
            Plays = (int)Math.Round(all.Sum(t => t.Plays)),
            Songs = all.Count,
            Artists = all.Select(t => TrackKey.Normalize(t.Track.DisplayArtist)).Distinct().Count(),
            AllTimeMinutesOfOlderSongs = olderMinutes,
            MinutesChangePercent = comparable && previous!.Totals.Minutes is > 0 and var pm ? Math.Round((minutes - pm) / pm * 100, 1) : null,
        };

        // ---- by month, week and season ------------------------------------------------------------------------
        var monthPlays = Apportion(Enumerable.Range(1, 12).Select(m => all.Sum(t => t.PlaysInMonth(m))).ToArray(), totals.Plays);
        var months = Enumerable.Range(1, 12).Select(m =>
        {
            var inMonth = all.Select(t => t.InMonths(m)).Where(x => x.Plays >= 0.5).ToList();
            var song = RankSongs(inMonth, null, take: 1).FirstOrDefault();
            var artist = Rank(inMonth.GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist)), g => g.Key,
                g => g.First().Track.DisplayArtist, g => Plural(g.Count(), "song"), null, take: 1).FirstOrDefault();
            return new MonthSummary(m, Math.Round(heard.Sum(t => t.InMonths(m).Minutes), 1),
                monthPlays[m - 1], song, artist, all.Any(t => t.EstimatedMonths.Contains(m)));
        }).ToList();

        var summer = all.Select(t => t.InMonths(6, 7, 8)).Where(x => x.Plays >= 0.5).ToList();
        var songOfSummer = RankSongs(summer, null, take: 1).FirstOrDefault();

        WeekSummary? busiest = null;
        var days = heard.SelectMany(t => t.Days.Select(d => (d.Key, d.Value.minutes, d.Value.plays, d.Value.estimated)))
            .GroupBy(d => StartOfWeek(d.Key))
            .Select(g => new WeekSummary(g.Key, Math.Round(g.Sum(x => x.minutes), 1), (int)Math.Round(g.Sum(x => x.plays)), g.Any(x => x.estimated)))
            .OrderByDescending(w => w.Minutes).ToList();
        if (days.Count > 0 && days[0].Minutes > 0) busiest = days[0];

        var seasons = new (string name, int[] months)[]
        {
            ("Winter", [1, 2, 12]), ("Spring", [3, 4, 5]), ("Summer", [6, 7, 8]), ("Fall", [9, 10, 11]),
        }.Select(s => new SeasonSummary(s.name,
            Math.Round(s.months.Sum(m => months[m - 1].Minutes), 1), s.months.Sum(m => months[m - 1].Plays))).ToList();

        // ---- discoveries, comebacks, skips, additions, obsessions ---------------------------------------------
        var artistFirst = tracks.Values.Where(t => t.Owned != null && !exclusions.IsExcluded(t.Id))
            .GroupBy(t => TrackKey.Normalize(t.DisplayArtist))
            .ToDictionary(g => g.Key, g => (first: g.Min(t => t.Owned!.Value), name: g.OrderBy(t => t.Owned).First().DisplayArtist));

        List<Tally> byNewArtists;
        if (firstYear)
        {
            byNewArtists = played.Where(t => artistFirst.TryGetValue(TrackKey.Normalize(t.Track.DisplayArtist), out var a)
                && a.first >= jan1 && a.first < nextJan1).ToList();
        }
        else
        {
            var playedBefore = counts.Values.Where(c => tracks.ContainsKey(c.TrackId) && c.AllTimePlaysAsOf(snapshots, start!.TakenAt) > 0)
                .Select(c => TrackKey.Normalize(tracks[c.TrackId].DisplayArtist)).ToHashSet();
            byNewArtists = played.Where(t => !playedBefore.Contains(TrackKey.Normalize(t.Track.DisplayArtist))).ToList();
        }
        var discoveries = topArtistsFrom(byNewArtists);
        var discoverySongs = RankSongs(byNewArtists.Select(t => t.Total), null, take: PlaylistKeep);
        List<RankedItem> topArtistsFrom(IEnumerable<Tally> items) =>
            Rank(items.Select(t => t.Total).GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist)),
                g => g.Key, g => g.First().Track.DisplayArtist, g => Plural(g.Count(), "song"), null);

        var comebacks = firstYear ? null : Comebacks(snapshots, start!, Local(tz, o.Year - 1, 1, 1), counts, tracks, exclusions, played);
        List<RankedItem>? comebackSongs = null;
        if (comebacks != null)
        {
            var comebackArtists = comebacks.Select(c => c.Key).ToHashSet();
            comebackSongs = RankSongs(played.Where(t => comebackArtists.Contains(TrackKey.Normalize(t.Track.DisplayArtist)))
                .Select(t => t.Total), null, take: PlaylistKeep);
        }

        var mostSkipped = played.Where(t => t.Skips >= 2.5).OrderByDescending(t => t.Skips).ThenBy(t => t.Track.Title).Take(10)
            .Select((t, i) => Song(i + 1, t.Total) with { Skips = (int)Math.Round(t.Skips) }).ToList();

        var bestNew = RankSongs(played.Where(t => IsNewThisYear(t.Track)).Select(t => t.Total), null, take: 10);

        var obsessed = counts.Values
            .Where(c => !exclusions.IsExcluded(c.TrackId) && tracks.TryGetValue(c.TrackId, out var t) && t.Owned != null)
            .Select(c =>
            {
                var t = tracks[c.TrackId];
                int plays = c.PlaysSinceOwnedAsOf(snapshots, end.TakenAt);   // a re-bought song starts over
                int daysOwned = (int)Math.Floor((end.TakenAt - t.Owned!.Value).TotalDays);
                return (t, plays, daysOwned);
            })
            .Where(x => x.daysOwned >= ObsessedMinDays && x.plays >= ObsessedMinPlays)
            .OrderByDescending(x => (double)x.plays / x.daysOwned).ThenByDescending(x => x.plays).Take(PlaylistKeep)
            .Select((x, i) => new ObsessedItem(i + 1, x.t.Key, x.t.Title, x.t.DisplayArtist, x.plays, x.daysOwned,
                Math.Round((double)x.plays / x.daysOwned, 2), x.t.Owned!.Value, x.t.Id))
            .ToList();

        // Songs with many all-time plays that weren't played in the last six months (as of the end snapshot).
        var forgottenBefore = end.TakenAt.AddMonths(-ForgottenMonths);
        var forgotten = counts.Values
            .Where(c => !exclusions.IsExcluded(c.TrackId) && tracks.ContainsKey(c.TrackId)
                        && lastPlayed.GetValueOrDefault(c.TrackId) is { } lp && lp < forgottenBefore)
            .Select(c => Listened.InFull(tracks[c.TrackId], c.AllTimePlaysAsOf(snapshots, end.TakenAt)))
            .Where(x => x.Plays >= ForgottenMinPlays)
            .OrderByDescending(x => x.Plays).ThenBy(x => x.Track.Title).Take(PlaylistKeep)
            .Select((x, i) => Song(i + 1, x)).ToList();

        var discovery = Timeline(tracks.Values.Where(t => !exclusions.IsExcluded(t.Id)), artistFirst, jan1, nextJan1, tz);

        // ---- footnotes ------------------------------------------------------------------------------------------
        var notes = new List<string>();
        if (firstYear)
            notes.Add($"Rewound started counting in {o.Year}, so there's no snapshot from New Year's. Songs added this year show exact plays; " +
                      "older songs show all-time plays in \"All-time favorites\".");
        if (anyEstimated)
            notes.Add($"Some monthly numbers are estimates: when snapshots are more than {EstimatedGapDays:0} days apart, plays are spread evenly across the gap.");
        foreach (var s in streaming)
            notes.Add($"{s.Service} adds {s.Plays:N0} plays and {s.Minutes:N0} minutes, from your data download (it goes up to {TimeZoneInfo.ConvertTime(s.UpTo, tz):MM/dd/yyyy}).{HolidaysOut(s)} " +
                      "A stream counts as a play from 30 seconds on. Most obsessed, discoveries, comebacks and skips are about your library only.");
        int noGenre = all.Count(t => t.Track.Genre.Length == 0);
        if (noGenre > 0) notes.Add($"{noGenre} played {(noGenre == 1 ? "song has" : "songs have")} no genre, so top genres leave them out.{StreamedGenres(streaming)}");
        foreach (var reset in store.ResetEvents().Where(r => r.DetectedAt >= from && r.DetectedAt <= to))
            notes.Add($"Your phone was reset or replaced on {reset.DetectedAt.ToLocalTime():MM/dd/yyyy}. Plays were counted through it.");
        int copied = counts.Values.Where(c => !exclusions.IsExcluded(c.TrackId)).Count(c => c.CopiedPlays > 0);
        if (copied > 0) notes.Add($"{copied} {(copied == 1 ? "song's count" : "songs' counts")} went up without being played (plays copied from another copy), so those plays aren't counted.");
        var impossible = counts.Values.Where(c => c.ImpossiblePlays > 0 && !exclusions.IsExcluded(c.TrackId)).ToList();
        if (impossible.Count > 0)
            notes.Add($"{impossible.Count} {(impossible.Count == 1 ? "song's count" : "songs' counts")} jumped by more plays than could fit in the time ({impossible.Sum(c => c.ImpossiblePlays):N0} in all), " +
                      "usually a damaged file your phone skips through, so those plays aren't counted.");
        if (exclusions.Names.Count > 0)
            notes.Add($"Left out, as set in Settings: {Join(exclusions.Names)} ({exclusions.TrackIds.Count:N0} {(exclusions.TrackIds.Count == 1 ? "song" : "songs")}).");

        return new WrappedReport
        {
            Year = o.Year,
            Profile = ProfileSettings.Name(store),
            Mode = firstYear ? "firstYear" : "year",
            GeneratedAt = o.Now,
            Period = new Period(from, to, start?.Id, end.Id, start?.TakenAt, end.TakenAt),
            Totals = totals,
            TopSongs = topSongs,
            TopArtists = topArtists,
            TopAlbums = topAlbums,
            TopGenres = topGenres,
            Streaming = streaming,
            TopListsFrom = listsFrom,
            AllTimeFavorites = allTimeFavorites,
            ByMonth = months,
            SongOfTheSummer = songOfSummer,
            BusiestWeek = busiest,
            Seasons = seasons,
            NewDiscoveries = discoveries,
            NewDiscoverySongs = discoverySongs,
            Comebacks = comebacks,
            ComebackSongs = comebackSongs,
            ForgottenFavorites = forgotten,
            MostSkipped = mostSkipped,
            BestNewAdditions = bestNew,
            MostObsessed = obsessed,
            Discovery = discovery,
            LeftOut = exclusions.Names.ToList(),
            LeftOutSongs = exclusions.TrackIds.Count,
            Notes = notes,
        };
    }

    internal static string HolidaysOut(StreamedPart s) =>
        s.HolidayPlays == 0 ? "" : $" {Plural(s.HolidayPlays, "more play")} of holiday songs there {(s.HolidayPlays == 1 ? "is" : "are")} left out.";

    internal static string StreamedGenres(List<StreamedPart> streaming) => streaming.Count == 0 ? "" :
        $" {Join(streaming.Select(s => s.Service).ToList())} doesn't say a song's genre in the download, so streamed songs get the one your library gives their artist.";

    /// <summary>The library's tallies with the streams in [from, to) added, and what each service added.</summary>
    (List<Tally> Heard, List<StreamedPart> Parts) AddStreams(List<Tally> played, DateTimeOffset from, DateTimeOffset to,
        Dictionary<long, TrackRow> tracks, Exclusions exclusions, TimeZoneInfo tz)
    {
        var (streams, holidayPlays) = StreamingHistory.Counted(store, from, to);
        if (streams.Count == 0) return (played, []);
        var tallies = played.ToDictionary(t => t.Track.Id, t => t.Copy());
        var songs = new StreamedSongs(tracks, exclusions, t => tallies.TryGetValue(t.Id, out var tally) ? tally.Plays : 0);
        var parts = new Dictionary<string, (double Minutes, int Plays)>();
        foreach (var (service, s) in streams)
        {
            if (songs.Track(s.Title, s.Artist, s.Album) is not { } track) continue;
            if (!tallies.TryGetValue(track.Id, out var tally)) tallies[track.Id] = tally = new Tally(track);
            tally.Add(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.At, tz).DateTime), new Listened(track, s.Counts ? 1 : 0, s.Minutes), estimated: false);
            var part = parts.GetValueOrDefault(service);
            parts[service] = (part.Minutes + s.Minutes, part.Plays + (s.Counts ? 1 : 0));
        }
        var upTo = store.StreamedServices().ToDictionary(s => s.Service, s => s.Last);
        return ([.. tallies.Values], [.. parts.Where(p => p.Value.Plays > 0).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new StreamedPart(p.Key, Math.Round(p.Value.Minutes, 1), p.Value.Plays, upTo[p.Key]) { HolidayPlays = holidayPlays.GetValueOrDefault(p.Key) })]);
    }

    /// <summary>
    /// Artists and songs with big plays this year after near-zero last year (SPEC §7.6). Needs a snapshot near
    /// last New Year's too; otherwise null, and the page is hidden.
    /// </summary>
    static List<RankedItem>? Comebacks(List<SnapshotRow> snapshots, SnapshotRow start, DateTimeOffset lastJan1, Dictionary<long, TrackCount> counts,
        Dictionary<long, TrackRow> tracks, Exclusions exclusions, List<Tally> played)
    {
        var lastYearStart = NearestNewYear(snapshots, lastJan1, before: start.TakenAt);
        if (lastYearStart is null || (start.TakenAt - lastYearStart.TakenAt).TotalDays < 300) return null;

        var lastYear = new Dictionary<string, double>();
        var ownedBefore = new HashSet<string>();
        foreach (var c in counts.Values)
        {
            if (exclusions.IsExcluded(c.TrackId) || !tracks.TryGetValue(c.TrackId, out var t)) continue;
            var artist = TrackKey.Normalize(t.DisplayArtist);
            if (c.AllTimePlaysAsOf(snapshots, lastYearStart.TakenAt) > 0 || (t.Owned is { } o && o < lastYearStart.TakenAt)) ownedBefore.Add(artist);
            double plays = c.Intervals.Where(i => i.Kind != IntervalKind.Backfill)
                .Sum(i => i.Plays * Overlap(i.From, i.To, lastYearStart.TakenAt, start.TakenAt));
            lastYear[artist] = lastYear.GetValueOrDefault(artist) + plays;
        }

        return Rank(played.Select(t => t.Total).GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist))
                .Where(g => ownedBefore.Contains(g.Key) && lastYear.GetValueOrDefault(g.Key) <= 2 && g.Sum(x => x.Plays) >= 15),
            g => g.Key, g => g.First().Track.DisplayArtist, g => $"{lastYear.GetValueOrDefault(g.Key):0} plays last year", null, take: 10);
    }

    /// <summary>When each artist first entered the library, by month (SPEC §7.10). Needs no snapshots.</summary>
    static DiscoveryTimeline Timeline(IEnumerable<TrackRow> tracks, Dictionary<string, (DateTimeOffset first, string name)> artistFirst,
        DateTimeOffset jan1, DateTimeOffset nextJan1, TimeZoneInfo tz)
    {
        var songsByMonth = tracks.Where(t => t.Owned is { } o && o >= jan1 && o < nextJan1)
            .GroupBy(t => TimeZoneInfo.ConvertTime(t.Owned!.Value, tz).Month).ToDictionary(g => g.Key, g => g.Count());
        var artistsByMonth = artistFirst.Values.Where(a => a.first >= jan1 && a.first < nextJan1)
            .GroupBy(a => TimeZoneInfo.ConvertTime(a.first, tz).Month)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => a.first).Select(a => a.name).ToList());
        var months = Enumerable.Range(1, 12)
            .Select(m => new DiscoveryMonth(m, songsByMonth.GetValueOrDefault(m), artistsByMonth.GetValueOrDefault(m) ?? []))
            .ToList();
        return new DiscoveryTimeline
        {
            Months = months,
            BiggestMonth = months.Where(m => m.NewSongs > 0).OrderByDescending(m => m.NewSongs).FirstOrDefault(),
            NewArtists = months.Sum(m => m.NewArtists.Count),
            NewSongs = months.Sum(m => m.NewSongs),
        };
    }

    // ------------------------------------------------------------------ ranking

    internal static List<RankedItem> RankSongs(IEnumerable<Listened> items, List<RankedItem>? previous, int take = Keep)
    {
        var ranked = items.Where(x => x.Plays >= 0.5)
            .OrderByDescending(x => x.Plays).ThenByDescending(x => x.Minutes).ThenBy(x => x.Track.Title)
            .Take(take).Select((x, i) => Song(i + 1, x)).ToList();
        return Mark(ranked, previous);
    }

    /// <summary>A song that's only streamed has no track in the library, so no track ID.</summary>
    static RankedItem Song(int rank, Listened x) =>
        new(rank, x.Track.Key, x.Track.Title, x.Track.DisplayArtist, (int)Math.Round(x.Plays), Math.Round(x.Minutes, 1)) { TrackId = x.Track.Id > 0 ? x.Track.Id : null };

    internal static List<RankedItem> Rank<TGroup>(IEnumerable<TGroup> groups, Func<TGroup, string> key, Func<TGroup, string> title,
        Func<TGroup, string> subtitle, List<RankedItem>? previous, int take = Keep)
        where TGroup : IEnumerable<Listened>
    {
        var ranked = groups
            .Select(g => (g, plays: g.Sum(x => x.Plays), minutes: g.Sum(x => x.Minutes)))
            .Where(x => x.plays >= 0.5)
            .OrderByDescending(x => x.plays).ThenByDescending(x => x.minutes).ThenBy(x => title(x.g))
            .Take(take)
            .Select((x, i) => new RankedItem(i + 1, key(x.g), title(x.g), subtitle(x.g), (int)Math.Round(x.plays), Math.Round(x.minutes, 1)))
            .ToList();
        return Mark(ranked, previous);
    }

    /// <summary>▲/▼/NEW against last year's finalized list.</summary>
    static List<RankedItem> Mark(List<RankedItem> now, List<RankedItem>? previous)
    {
        if (previous is null) return now;
        var ranks = previous.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Min(p => p.Rank));
        return now.Select(n => ranks.TryGetValue(n.Key, out var r) ? n with { PreviousRank = r } : n with { IsNew = true }).ToList();
    }

    /// <summary>Rounds shares to whole numbers that add up to <paramref name="total"/> (largest remainder first).</summary>
    internal static int[] Apportion(double[] values, int total)
    {
        var result = values.Select(v => (int)Math.Floor(v)).ToArray();
        int left = total - result.Sum();
        foreach (var i in Enumerable.Range(0, values.Length).OrderByDescending(i => values[i] - Math.Floor(values[i])).ThenBy(i => i))
        {
            if (left <= 0) break;
            if (values[i] <= 0) continue;
            result[i]++;
            left--;
        }
        return result;
    }

    internal static string AlbumArtist(TrackRow t) => string.IsNullOrWhiteSpace(t.AlbumArtist) ? t.DisplayArtist : t.AlbumArtist.Trim();

    internal static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    // ------------------------------------------------------------------ time

    /// <summary>The snapshot nearest <paramref name="newYear"/>, within ±45 days, taken before <paramref name="before"/>.</summary>
    internal static SnapshotRow? NearestNewYear(IEnumerable<SnapshotRow> snapshots, DateTimeOffset newYear, DateTimeOffset? before = null) =>
        snapshots
            .Where(s => Math.Abs((s.TakenAt - newYear).TotalDays) <= NewYearWindowDays && (before is null || s.TakenAt < before))
            .OrderBy(s => Math.Abs((s.TakenAt - newYear).TotalDays))
            .ThenBy(s => s.TakenAt)
            .FirstOrDefault();

    /// <summary>"a", "a and b", "a, b and c".</summary>
    internal static string Join(IReadOnlyList<string> items) =>
        items.Count <= 1 ? string.Concat(items) : $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}";

    static DateTimeOffset Local(TimeZoneInfo tz, int year, int month, int day)
    {
        var local = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, tz.GetUtcOffset(local));
    }

    static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    static DateOnly StartOfWeek(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));   // weeks start on Monday

    /// <summary>The share of [from, to] that falls inside [winFrom, winTo].</summary>
    static double Overlap(DateTimeOffset from, DateTimeOffset to, DateTimeOffset winFrom, DateTimeOffset winTo)
    {
        double total = (to - from).TotalSeconds;
        if (total <= 0) return to > winFrom && to <= winTo ? 1 : 0;
        var a = from > winFrom ? from : winFrom;
        var b = to < winTo ? to : winTo;
        return b > a ? (b - a).TotalSeconds / total : 0;
    }

    /// <summary>Splits an interval's plays across the local days it covers, inside [winFrom, winTo]. Fractions of the whole interval.</summary>
    internal static List<(DateOnly day, double fraction)> Spread(PlayInterval iv, DateTimeOffset winFrom, DateTimeOffset winTo, TimeZoneInfo tz)
    {
        var result = new List<(DateOnly, double)>();
        double total = (iv.To - iv.From).TotalSeconds;
        if (total <= 0)
        {
            if (iv.To > winFrom && iv.To <= winTo) result.Add((DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(iv.To, tz).DateTime), 1));
            return result;
        }
        var a = iv.From > winFrom ? iv.From : winFrom;
        var b = iv.To < winTo ? iv.To : winTo;
        var cursor = a;
        while (cursor < b)
        {
            var local = TimeZoneInfo.ConvertTime(cursor, tz);
            var day = DateOnly.FromDateTime(local.DateTime);
            // The next local midnight, computed from the next date (not +24 h: a daylight-saving day is 23 or 25 hours).
            var next = day.AddDays(1);
            var nextMidnight = Local(tz, next.Year, next.Month, next.Day);
            if (nextMidnight <= cursor) nextMidnight = cursor.AddHours(1);   // never stall
            var segmentEnd = nextMidnight < b ? nextMidnight : b;
            result.Add((day, (segmentEnd - cursor).TotalSeconds / total));
            cursor = segmentEnd;
        }
        return result;
    }

    static Dictionary<long, DateTimeOffset?> LastPlayedAt(List<ObservationRow> observations, List<SnapshotRow> snapshots, SnapshotRow end)
    {
        var upTo = snapshots.Where(s => s.TakenAt <= end.TakenAt).Select(s => s.Id).ToHashSet();
        return observations.Where(o => upTo.Contains(o.SnapshotId))
            .GroupBy(o => o.TrackId)
            .ToDictionary(g => g.Key, g => g.Max(o => o.LastPlayed));
    }

    /// <summary>One song's plays in the period, by day.</summary>
    sealed class Tally(TrackRow track)
    {
        public TrackRow Track { get; } = track;
        public double Plays { get; private set; }
        public double Minutes { get; private set; }
        public double Skips { get; set; }
        public Listened Total => new(Track, Plays, Minutes);
        public Dictionary<DateOnly, (double plays, double minutes, bool estimated)> Days { get; } = [];
        public HashSet<int> EstimatedMonths { get; } = [];

        public void Add(DateOnly day, Listened x, bool estimated)
        {
            Plays += x.Plays;
            Minutes += x.Minutes;
            var cur = Days.GetValueOrDefault(day);
            Days[day] = (cur.plays + x.Plays, cur.minutes + x.Minutes, cur.estimated || estimated);
            if (estimated && x.Plays > 0) EstimatedMonths.Add(day.Month);
        }

        public Tally Copy()
        {
            var copy = new Tally(Track) { Plays = Plays, Minutes = Minutes, Skips = Skips };
            foreach (var (day, value) in Days) copy.Days[day] = value;
            copy.EstimatedMonths.UnionWith(EstimatedMonths);
            return copy;
        }

        public double PlaysInMonth(int month) => Days.Where(d => d.Key.Month == month).Sum(d => d.Value.plays);

        public Listened InMonths(params ReadOnlySpan<int> months)
        {
            double plays = 0, minutes = 0;
            foreach (var (day, value) in Days)
                if (months.Contains(day.Month)) { plays += value.plays; minutes += value.minutes; }
            return new Listened(Track, plays, minutes);
        }
    }
}
