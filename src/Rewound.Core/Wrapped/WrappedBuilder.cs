using System.Text.Json;
using Rewound.Core.Counting;
using Rewound.Core.Storage;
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
                    tally.Plays += iv.Plays * fraction;
                    tally.Skips += iv.Skips * fraction;
                    // A start snapshot from late December (or an end in early January) belongs to this year's first (last) month.
                    var inYear = day.Year < o.Year ? new DateOnly(o.Year, 1, 1) : day.Year > o.Year ? new DateOnly(o.Year, 12, 31) : day;
                    tally.AddDay(inYear, iv.Plays * fraction, estimated);
                }
            }
        }
        var played = perTrack.Values.Where(t => t.Plays >= 0.5).ToList();

        // ---- last year, for ▲/▼/NEW and the minutes change ---------------------------------------------------
        var previous = store.FinalizedReport(o.Year - 1) is { } row ? JsonSerializer.Deserialize<WrappedReport>(row.Json, Json) : null;

        // ---- headline lists -------------------------------------------------------------------------------------
        var lastPlayed = LastPlayedAt(observations, snapshots, end);
        List<RankedItem>? allTimeFavorites = null;
        double? olderMinutes = null;
        string listsFrom = firstYear ? "exact" : "year";
        List<(TrackRow track, double plays)> source = played.Select(t => (t.Track, t.Plays)).ToList();

        if (firstYear)
        {
            var older = counts.Values
                .Where(c => !exclusions.IsExcluded(c.TrackId) && tracks.TryGetValue(c.TrackId, out var t) && !IsNewThisYear(t)
                            && lastPlayed.GetValueOrDefault(c.TrackId) is { } lp && lp >= jan1 && lp < nextJan1)
                .Select(c => (track: tracks[c.TrackId], plays: (double)c.AllTimePlaysAsOf(snapshots, end.TakenAt)))
                .Where(x => x.plays > 0)
                .ToList();
            allTimeFavorites = RankSongs(older, previous: null);
            olderMinutes = Math.Round(older.Sum(x => x.plays * x.track.DurationMs / 60000.0), 1);
            // SPEC §6: songs added this year lead the headline lists whenever they fill them.
            if (played.Count < 10)
            {
                listsFrom = "allTime";
                source = older;
            }
        }

        var topSongs = RankSongs(source, previous?.TopSongs);
        var topArtists = Rank(source.GroupBy(x => TrackKey.Normalize(x.track.DisplayArtist)),
            g => g.Key, g => g.First().track.DisplayArtist, g => Plural(g.Count(), "song"), previous?.TopArtists);
        var topAlbums = Rank(source.Where(x => x.track.Album.Length > 0)
                .GroupBy(x => $"{TrackKey.Normalize(x.track.Album)}|{TrackKey.Normalize(AlbumArtist(x.track))}"),
            g => g.Key, g => g.First().track.Album, g => AlbumArtist(g.First().track), previous?.TopAlbums);
        var topGenres = Rank(source.Where(x => x.track.Genre.Length > 0).GroupBy(x => x.track.Genre.Trim().ToLowerInvariant()),
            g => g.Key, g => g.First().track.Genre.Trim(),
            g => Plural(g.Select(x => TrackKey.Normalize(x.track.DisplayArtist)).Distinct().Count(), "artist"), previous?.TopGenres, take: 20);

        // ---- totals ---------------------------------------------------------------------------------------------
        double minutes = played.Sum(t => t.Minutes);
        var totals = new Totals
        {
            Minutes = Math.Round(minutes, 1),
            Plays = (int)Math.Round(played.Sum(t => t.Plays)),
            Songs = played.Count,
            Artists = played.Select(t => TrackKey.Normalize(t.Track.DisplayArtist)).Distinct().Count(),
            AllTimeMinutesOfOlderSongs = olderMinutes,
            MinutesChangePercent = previous?.Totals.Minutes is > 0 and var pm ? Math.Round((minutes - pm) / pm * 100, 1) : null,
        };

        // ---- by month, week and season ------------------------------------------------------------------------
        var monthPlays = Apportion(Enumerable.Range(1, 12).Select(m => played.Sum(t => t.PlaysInMonth(m))).ToArray(), totals.Plays);
        var months = Enumerable.Range(1, 12).Select(m =>
        {
            var inMonth = played.Select(t => (t.Track, plays: t.PlaysInMonth(m))).Where(x => x.plays >= 0.5).ToList();
            var song = RankSongs(inMonth, null, take: 1).FirstOrDefault();
            var artist = Rank(inMonth.GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist)), g => g.Key,
                g => g.First().Track.DisplayArtist, g => Plural(g.Count(), "song"), null, take: 1).FirstOrDefault();
            return new MonthSummary(m, Math.Round(played.Sum(t => t.MinutesInMonth(m)), 1),
                monthPlays[m - 1], song, artist, played.Any(t => t.EstimatedMonths.Contains(m)));
        }).ToList();

        var summer = played.Select(t => (t.Track, plays: t.PlaysInMonth(6) + t.PlaysInMonth(7) + t.PlaysInMonth(8)))
            .Where(x => x.plays >= 0.5).ToList();
        var songOfSummer = RankSongs(summer, null, take: 1).FirstOrDefault();

        WeekSummary? busiest = null;
        var days = played.SelectMany(t => t.Days.Select(d => (d.Key, minutes: d.Value.plays * t.Track.DurationMs / 60000.0, d.Value.plays, d.Value.estimated)))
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
        var discoverySongs = RankSongs(byNewArtists.Select(t => (t.Track, t.Plays)), null, take: PlaylistKeep);
        List<RankedItem> topArtistsFrom(IEnumerable<Tally> items) =>
            Rank(items.Select(t => (t.Track, t.Plays)).GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist)),
                g => g.Key, g => g.First().Track.DisplayArtist, g => Plural(g.Count(), "song"), null);

        var comebacks = firstYear ? null : Comebacks(snapshots, start!, Local(tz, o.Year - 1, 1, 1), counts, tracks, exclusions, played);
        List<RankedItem>? comebackSongs = null;
        if (comebacks != null)
        {
            var comebackArtists = comebacks.Select(c => c.Key).ToHashSet();
            comebackSongs = RankSongs(played.Where(t => comebackArtists.Contains(TrackKey.Normalize(t.Track.DisplayArtist)))
                .Select(t => (t.Track, t.Plays)), null, take: PlaylistKeep);
        }

        var mostSkipped = played.Where(t => t.Skips >= 2.5).OrderByDescending(t => t.Skips).ThenBy(t => t.Track.Title).Take(10)
            .Select((t, i) => Song(i + 1, t.Track, t.Plays) with { Skips = (int)Math.Round(t.Skips) }).ToList();

        var bestNew = RankSongs(played.Where(t => IsNewThisYear(t.Track)).Select(t => (t.Track, t.Plays)), null, take: 10);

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
            .Select(c => (track: tracks[c.TrackId], plays: (double)c.AllTimePlaysAsOf(snapshots, end.TakenAt)))
            .Where(x => x.plays >= ForgottenMinPlays)
            .OrderByDescending(x => x.plays).ThenBy(x => x.track.Title).Take(PlaylistKeep)
            .Select((x, i) => Song(i + 1, x.track, x.plays)).ToList();

        var discovery = Timeline(tracks.Values.Where(t => !exclusions.IsExcluded(t.Id)), artistFirst, jan1, nextJan1, tz);

        // ---- footnotes ------------------------------------------------------------------------------------------
        var notes = new List<string>();
        if (firstYear)
            notes.Add($"Rewound started counting in {o.Year}, so there's no snapshot from New Year's. Songs added this year show exact plays; " +
                      "older songs show all-time plays in \"All-time favorites\".");
        if (anyEstimated)
            notes.Add($"Some monthly numbers are estimates: when snapshots are more than {EstimatedGapDays:0} days apart, plays are spread evenly across the gap.");
        int noGenre = played.Count(t => t.Track.Genre.Length == 0);
        if (noGenre > 0) notes.Add($"{noGenre} played {(noGenre == 1 ? "song has" : "songs have")} no genre, so top genres leave them out.");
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

        return Rank(played.Select(t => (t.Track, t.Plays)).GroupBy(x => TrackKey.Normalize(x.Track.DisplayArtist))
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

    internal static List<RankedItem> RankSongs(IEnumerable<(TrackRow track, double plays)> items, List<RankedItem>? previous, int take = Keep)
    {
        var ranked = items.Where(x => x.plays >= 0.5)
            .OrderByDescending(x => x.plays).ThenByDescending(x => x.plays * x.track.DurationMs).ThenBy(x => x.track.Title)
            .Take(take).Select((x, i) => Song(i + 1, x.track, x.plays)).ToList();
        return Mark(ranked, previous);
    }

    static RankedItem Song(int rank, TrackRow t, double plays) =>
        new(rank, t.Key, t.Title, t.DisplayArtist, (int)Math.Round(plays), Math.Round(plays * t.DurationMs / 60000.0, 1)) { TrackId = t.Id };

    internal static List<RankedItem> Rank<TGroup>(IEnumerable<TGroup> groups, Func<TGroup, string> key, Func<TGroup, string> title,
        Func<TGroup, string> subtitle, List<RankedItem>? previous, int take = Keep)
        where TGroup : IEnumerable<(TrackRow track, double plays)>
    {
        var ranked = groups
            .Select(g => (g, plays: g.Sum(x => x.plays), minutes: g.Sum(x => x.plays * x.track.DurationMs / 60000.0)))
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
        public double Plays { get; set; }
        public double Skips { get; set; }
        public double Minutes => Plays * Track.DurationMs / 60000.0;
        public Dictionary<DateOnly, (double plays, bool estimated)> Days { get; } = [];
        public HashSet<int> EstimatedMonths { get; } = [];

        public void AddDay(DateOnly day, double plays, bool estimated)
        {
            var cur = Days.GetValueOrDefault(day);
            Days[day] = (cur.plays + plays, cur.estimated || estimated);
            if (estimated && plays > 0) EstimatedMonths.Add(day.Month);
        }

        public double PlaysInMonth(int month) => Days.Where(d => d.Key.Month == month).Sum(d => d.Value.plays);
        public double MinutesInMonth(int month) => PlaysInMonth(month) * Track.DurationMs / 60000.0;
    }
}
