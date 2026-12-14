using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.Core.Playlists;

/// <summary>The kinds of Rewound playlist (SPEC §7), in the order they're shown.</summary>
public enum RewoundPlaylistKind
{
    Top50,
    MostObsessed,
    YearByMonth,
    NewDiscoveries,
    Comebacks,
    ForgottenFavorites,
    MostSkipped,
}

/// <summary>A song for a Rewound playlist. <see cref="ITunesPid"/> is null when iTunes doesn't have the song.</summary>
public sealed record PlaylistSong(long TrackId, string? ITunesPid, string Title, string Artist)
{
    public string Display => $"{(Artist.Length > 0 ? Artist : "No artist")} – {Title}";
}

/// <summary>
/// One Rewound playlist as it should be now: its songs in order, the songs that can't be in it because iTunes doesn't
/// have them, whether it's switched on, and what Rewound recorded about it last time (null if never made).
/// </summary>
public sealed record RewoundPlaylistPlan(
    RewoundPlaylistKind Kind,
    int Year,
    string Name,
    string About,
    IReadOnlyList<PlaylistSong> Songs,
    IReadOnlyList<PlaylistSong> NotInITunes,
    bool On,
    RewoundPlaylistRow? Row)
{
    public bool IsStopped => Row?.Stopped != null;
    public bool IsMade => Row is { ITunesPid: not null, Stopped: null };
}

/// <summary>
/// Rewound playlists (SPEC §7): real iTunes playlists made from a year's Rewind, in a "Rewound" folder, which iTunes'
/// sync then carries to the phone. Rewound owns them: it fills each one in rank order and replaces its songs when the
/// Rewind changes. A playlist renamed or deleted in iTunes is left alone from then on, until the user recreates it.
/// This class works out what each playlist should hold; <see cref="ITunesRewoundPlaylistWriter"/> does the writing.
/// </summary>
public static class RewoundPlaylists
{
    public const string FolderName = "Rewound";
    const string FolderSetting = "rewound_playlists.folder_pid", OffSetting = "rewound_playlists.off";

    /// <summary>Most Skipped is a "maybe delete these" list, so it starts switched off.</summary>
    static readonly RewoundPlaylistKind[] OffByDefault = [RewoundPlaylistKind.MostSkipped];

    public static string Title(RewoundPlaylistKind kind) => kind switch
    {
        RewoundPlaylistKind.Top50 => "Top 50",
        RewoundPlaylistKind.MostObsessed => "Most Obsessed",
        RewoundPlaylistKind.YearByMonth => "Year by Month",
        RewoundPlaylistKind.NewDiscoveries => "New Discoveries",
        RewoundPlaylistKind.Comebacks => "Comebacks",
        RewoundPlaylistKind.ForgottenFavorites => "Forgotten Favorites",
        _ => "Most Skipped",
    };

    public static string Name(RewoundPlaylistKind kind, int year) => $"Rewound · {year} {Title(kind)}";

    public static string About(RewoundPlaylistKind kind, WrappedReport report) => kind switch
    {
        RewoundPlaylistKind.Top50 => report.TopListsFrom switch
        {
            "exact" when report.AllTimeFavorites is { Count: > 0 } =>
                $"Your most-played songs: songs added in {report.Year} by their plays, and older songs you still play by all their plays (Rewound started counting this year).",
            "exact" => $"Your most-played songs of {report.Year} that you added this year, in rank order.",
            "allTime" => "Your most-played songs of all time that you still played this year, in rank order.",
            _ => $"Your most-played songs of {report.Year}, in rank order.",
        },
        RewoundPlaylistKind.MostObsessed => "The songs you play the most for how long you've had them (plays per day).",
        RewoundPlaylistKind.YearByMonth => "Each month's most-played song, January first.",
        RewoundPlaylistKind.NewDiscoveries => $"The most-played songs by artists you found in {report.Year}.",
        RewoundPlaylistKind.Comebacks => "Songs by artists you came back to this year after hardly playing them last year." +
            (report.Comebacks is null ? " It needs a full year of snapshots before this one, so it starts next year." : ""),
        RewoundPlaylistKind.ForgottenFavorites => "Songs with lots of plays that you haven't played in six months.",
        _ => "The songs you skipped the most. Off unless you switch it on.",
    };

    /// <summary>The songs a kind of playlist holds, from the report, in order and without repeats.</summary>
    public static IReadOnlyList<long> TrackIds(RewoundPlaylistKind kind, WrappedReport report)
    {
        IEnumerable<long?> ids = kind switch
        {
            RewoundPlaylistKind.Top50 => Top50(report).Select(s => s.TrackId),
            RewoundPlaylistKind.MostObsessed => report.MostObsessed.Select(o => (long?)o.TrackId),
            RewoundPlaylistKind.YearByMonth => report.ByMonth.OrderBy(m => m.Month).Select(m => m.TopSong?.TrackId),
            RewoundPlaylistKind.NewDiscoveries => report.NewDiscoverySongs.Select(s => s.TrackId),
            RewoundPlaylistKind.Comebacks => (report.ComebackSongs ?? []).Select(s => s.TrackId),
            RewoundPlaylistKind.ForgottenFavorites => report.ForgottenFavorites.Select(s => s.TrackId),
            _ => report.MostSkipped.Select(s => s.TrackId),
        };
        return ids.OfType<long>().Distinct().ToList();
    }

    /// <summary>
    /// The Top 50. In first-year mode the Rewind ranks songs added this year (exact plays) apart from older songs
    /// ("all-time favorites, still playing", all-time plays); the playlist merges the two by those same numbers, so the
    /// songs played most still make it.
    /// </summary>
    static IEnumerable<RankedItem> Top50(WrappedReport report) =>
        report.TopListsFrom == "exact" && report.AllTimeFavorites is { Count: > 0 } favorites
            ? report.TopSongs.Concat(favorites).OrderByDescending(s => s.Plays).Take(WrappedBuilder.Keep)
            : report.TopSongs;

    /// <summary>Every kind of playlist for the report's year, whether switched on or not.</summary>
    public static List<RewoundPlaylistPlan> Plan(RewoundStore store, WrappedReport report)
    {
        var tracks = store.Tracks().ToDictionary(t => t.Id);
        var rows = store.RewoundPlaylists().Where(r => r.Year == report.Year).ToDictionary(r => r.Kind);
        var off = Off(store);
        var plans = new List<RewoundPlaylistPlan>();
        foreach (var kind in Enum.GetValues<RewoundPlaylistKind>())
        {
            var songs = new List<PlaylistSong>();
            var missing = new List<PlaylistSong>();
            foreach (var id in TrackIds(kind, report))
            {
                if (!tracks.TryGetValue(id, out var t)) continue;
                var song = new PlaylistSong(t.Id, t.ITunesPid, t.Title, t.DisplayArtist);
                (t.ITunesPid != null ? songs : missing).Add(song);
            }
            plans.Add(new RewoundPlaylistPlan(kind, report.Year, rows.GetValueOrDefault(kind.ToString())?.Name ?? Name(kind, report.Year),
                About(kind, report), songs, missing, !off.Contains(kind), rows.GetValueOrDefault(kind.ToString())));
        }
        return plans;
    }

    // ------------------------------------------------------------------ settings

    public static HashSet<RewoundPlaylistKind> Off(RewoundStore store)
    {
        var value = store.GetSetting(OffSetting);
        if (value is null) return [.. OffByDefault];
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Enum.TryParse<RewoundPlaylistKind>(s, out var k) ? (RewoundPlaylistKind?)k : null)
            .OfType<RewoundPlaylistKind>().ToHashSet();
    }

    public static void SetOn(RewoundStore store, RewoundPlaylistKind kind, bool on)
    {
        var off = Off(store);
        if (on) off.Remove(kind); else off.Add(kind);
        store.SetSetting(OffSetting, string.Join(",", off.OrderBy(k => k)));
    }

    /// <summary>The persistent ID of the "Rewound" folder in iTunes, once made.</summary>
    public static string? FolderPid(RewoundStore store) => store.GetSetting(FolderSetting);

    public static void SetFolderPid(RewoundStore store, string? pid) => store.SetSetting(FolderSetting, pid);

    /// <summary>
    /// Records what an applied update did. A dry run records only that a playlist was renamed or deleted in iTunes: that's
    /// true either way, and nothing in iTunes is changed by noting it.
    /// </summary>
    public static void Record(RewoundStore store, RewoundPlaylistResult r, DateTimeOffset now)
    {
        if (r.DryRun && r.Outcome is not (RewoundPlaylistOutcome.Renamed or RewoundPlaylistOutcome.Deleted)) return;
        var p = r.Plan;
        switch (r.Outcome)
        {
            case RewoundPlaylistOutcome.Created or RewoundPlaylistOutcome.Updated or RewoundPlaylistOutcome.UpToDate when r.ITunesPid != null:
                store.SaveRewoundPlaylist(new RewoundPlaylistRow(p.Kind.ToString(), p.Year, p.Name, r.ITunesPid, now,
                    r.TrackIds ?? p.Songs.Select(s => s.TrackId).ToList(), null));
                break;
            case RewoundPlaylistOutcome.Renamed or RewoundPlaylistOutcome.Deleted when p.Row != null:
                store.SaveRewoundPlaylist(p.Row with { Stopped = r.Outcome == RewoundPlaylistOutcome.Renamed ? "renamed" : "deleted" });
                break;
        }
    }

    /// <summary>Writes every playlist that didn't go through, and why, to the log (the Results table goes when the app closes).</summary>
    public static void LogProblems(RewoundPlaylistWrite write)
    {
        foreach (var r in write.Results.Where(r => !r.Ok))
        {
            Diagnostics.AppLog.Info($"Rewound playlist \"{r.Plan.Name}\"{(r.DryRun ? " (dry run)" : "")}: {r.Outcome}. {r.Detail}");
            foreach (var (song, problem) in r.Problems) Diagnostics.AppLog.Info($"  {song.Display}: {problem}");
        }
    }

    /// <summary>Picks a playlist back up after it was renamed or deleted in iTunes: the next update makes it again.</summary>
    public static void Recreate(RewoundStore store, RewoundPlaylistKind kind, int year) => store.ForgetRewoundPlaylist(kind.ToString(), year);
}
