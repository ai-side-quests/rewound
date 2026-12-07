namespace MyRewound;

public class ReportBuilder
{
    const int Keep = 50;   // store top 50 so next year can say "up from #23"
    readonly DataStore _store;

    public ReportBuilder(DataStore store) => _store = store;

    public YearReport Build(int year, Snapshot current, string? name)
    {
        var report = new YearReport
        {
            Year = year,
            Name = name,
            GeneratedLocal = current.TakenLocal,
            LibraryPath = current.Source,
            LibrarySongs = current.Tracks.Count,
        };

        // ---- work out which plays count toward this year ----------------------------
        var baselineInfo = _store.NearestToNewYear(year, exclude: current.TakenLocal);
        Snapshot end = current;

        if (year < current.TakenLocal.Year)
        {
            // Looking back at a finished year: finish line is the snapshot nearest the following New Year's.
            var endInfo = _store.NearestToNewYear(year + 1, after: baselineInfo?.Date);
            if (endInfo != null) end = _store.LoadSnapshot(endInfo.Path);
            else report.Notes.Add($"No snapshot from around New Year's {year + 1}, so plays since then are included too.");
        }
        report.EndDate = end.TakenLocal;

        List<(TrackInfo Track, int Plays)> counted;
        HashSet<string> artistsBefore = new(StringComparer.OrdinalIgnoreCase);

        if (baselineInfo != null)
        {
            var baseline = _store.LoadSnapshot(baselineInfo.Path);
            report.Mode = "year";
            report.BaselineDate = baseline.TakenLocal;

            var byId = new Dictionary<string, TrackInfo>();
            var byKey = new Dictionary<string, TrackInfo>();
            foreach (var t in baseline.Tracks)
            {
                byId.TryAdd(t.Id, t);
                byKey.TryAdd(t.CompositeKey, t);
                if (t.Plays > 0) artistsBefore.Add(t.DisplayArtist);
            }

            counted = end.Tracks.Select(t =>
            {
                var before = byId.GetValueOrDefault(t.Id) ?? byKey.GetValueOrDefault(t.CompositeKey);
                return (t, Math.Max(0, t.Plays - (before?.Plays ?? 0)));
            }).ToList();
        }
        else
        {
            report.Mode = "lifetime";
            counted = end.Tracks.Select(t => (t, t.Plays)).ToList();
            report.Notes.Add("iTunes only keeps all-time play counts, so this first report ranks your all-time plays. " +
                             "It's saved as the starting line: next year's report will count only the plays in between.");
        }

        var played = counted.Where(x => x.Plays > 0).ToList();
        static double Mins((TrackInfo Track, int Plays) x) => x.Plays * x.Track.DurationMs / 60000.0;

        report.TotalPlays = played.Sum(x => x.Plays);
        report.TotalMinutes = played.Sum(Mins);
        report.UniqueSongs = played.Count;
        report.UniqueArtists = played.Select(x => x.Track.DisplayArtist).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        // ---- top lists --------------------------------------------------------------------
        report.TopSongs = Rank(played
            .OrderByDescending(x => x.Plays).ThenByDescending(Mins).ThenBy(x => x.Track.Name)
            .Select(x => Song(x.Track, x.Plays, Mins(x))));

        report.TopArtists = Rank(played
            .GroupBy(x => x.Track.DisplayArtist, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RankedItem
            {
                Key = g.Key.ToLowerInvariant(),
                Title = g.First().Track.DisplayArtist,
                Subtitle = Plural(g.Count(), "song"),
                Plays = g.Sum(x => x.Plays),
                Minutes = g.Sum(Mins),
            })
            .OrderByDescending(i => i.Plays).ThenByDescending(i => i.Minutes));

        report.TopAlbums = Rank(played
            .Where(x => !string.IsNullOrWhiteSpace(x.Track.Album))
            .GroupBy(x => (Album: x.Track.Album.Trim().ToLowerInvariant(),
                           Artist: (string.IsNullOrWhiteSpace(x.Track.AlbumArtist) ? x.Track.DisplayArtist : x.Track.AlbumArtist).Trim().ToLowerInvariant()))
            .Select(g =>
            {
                var t = g.First().Track;
                var artist = string.IsNullOrWhiteSpace(t.AlbumArtist) ? t.DisplayArtist : t.AlbumArtist.Trim();
                return new RankedItem
                {
                    Key = $"{g.Key.Album}|{g.Key.Artist}",
                    Title = t.Album.Trim(),
                    Subtitle = artist,
                    Plays = g.Sum(x => x.Plays),
                    Minutes = g.Sum(Mins),
                };
            })
            .OrderByDescending(i => i.Plays).ThenByDescending(i => i.Minutes));

        report.TopGenres = Rank(played
            .Where(x => !string.IsNullOrWhiteSpace(x.Track.Genre))
            .GroupBy(x => x.Track.Genre.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new RankedItem
            {
                Key = g.Key.ToLowerInvariant(),
                Title = g.Key,
                Subtitle = Plural(g.Select(x => x.Track.DisplayArtist).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "artist"),
                Plays = g.Sum(x => x.Plays),
                Minutes = g.Sum(Mins),
            })
            .OrderByDescending(i => i.Plays), take: 20);

        // ---- extras -----------------------------------------------------------------------
        report.NewAdditions = Rank(played
            .Where(x => x.Track.DateAdded?.Year == year)
            .OrderByDescending(x => x.Plays).ThenByDescending(Mins)
            .Select(x => Song(x.Track, x.Plays, Mins(x))), take: 10);

        if (report.Mode == "lifetime")
        {
            report.OnRotation = Rank(played
                .Where(x => x.Track.LastPlayed?.Year == year)
                .OrderByDescending(x => x.Plays).ThenByDescending(Mins)
                .Select(x => Song(x.Track, x.Plays, Mins(x))), take: 10);
        }
        else
        {
            report.NewArtists = Rank(report.TopArtists
                .Where(a => !artistsBefore.Contains(a.Title))
                .Select(Clone), take: 10);
        }

        CompareWithLastYear(report);
        return report;
    }

    void CompareWithLastYear(YearReport report)
    {
        var prev = _store.LoadReport(report.Year - 1);
        if (prev == null) return;

        report.HasPrevious = true;
        report.PreviousMode = prev.Mode;
        report.PrevTotalPlays = prev.TotalPlays;
        report.PrevTotalMinutes = prev.TotalMinutes;

        void Mark(List<RankedItem> now, List<RankedItem> before)
        {
            var ranks = new Dictionary<string, int>();
            foreach (var b in before) ranks.TryAdd(b.Key, b.Rank);
            foreach (var n in now)
            {
                if (ranks.TryGetValue(n.Key, out var r)) n.PrevRank = r;
                else n.IsNew = true;
            }
        }

        Mark(report.TopSongs, prev.TopSongs);
        Mark(report.TopArtists, prev.TopArtists);
        Mark(report.TopAlbums, prev.TopAlbums);
        Mark(report.TopGenres, prev.TopGenres);
    }

    static RankedItem Song(TrackInfo t, int plays, double minutes) => new()
    {
        Key = t.CompositeKey,   // survives library rebuilds, unlike Persistent ID
        Title = t.Name.Trim(),
        Subtitle = t.DisplayArtist,
        Plays = plays,
        Minutes = minutes,
    };

    static RankedItem Clone(RankedItem i) => new()
    {
        Key = i.Key, Title = i.Title, Subtitle = i.Subtitle, Plays = i.Plays, Minutes = i.Minutes,
    };

    static List<RankedItem> Rank(IEnumerable<RankedItem> items, int take = Keep)
    {
        var list = items.Take(take).ToList();
        for (int i = 0; i < list.Count; i++) list[i].Rank = i + 1;
        return list;
    }

    static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";
}
