using Rewound.Core.Library;
using Rewound.Core.Playlists;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class RewoundPlaylistTests
{
    static DateTimeOffset D(int y, int m, int d) => new(y, m, d, 12, 0, 0, TimeSpan.Zero);
    static readonly DateTimeOffset LongAgo = D(2020, 1, 1);

    static WrappedReport Setup(RewoundStore store)
    {
        var dev = store.AddDevice("U", "Phone", D(2026, 12, 5));
        new SnapshotService(store).Take(new SnapshotRequest(Read(LibrarySource.Phone, D(2026, 12, 5),
            Phone("N", "Bought This Year", "New Band", 140, sync: "00000000000000A1", added: D(2026, 6, 19)),
            Phone("M", "Phone Only", "New Band", 30, added: D(2026, 7, 1)),
            Phone("O", "Old Favorite", "Other", 355, sync: "00000000000000A2", added: LongAgo, lastPlayed: D(2026, 11, 30)),
            Phone("S", "Old And Silent", "Other", 90, sync: "00000000000000A3", added: LongAgo, lastPlayed: D(2024, 1, 1)),
            Phone("Q", "Old And Quiet", "Other", 5, sync: "00000000000000A4", added: LongAgo, lastPlayed: D(2024, 1, 1))), null, dev, SnapshotKinds.Manual));
        return new WrappedBuilder(store).Build(new WrappedOptions { Year = 2026, TimeZone = TimeZoneInfo.Utc, Now = D(2026, 12, 6) });
    }

    [Fact]
    public void The_report_has_songs_for_the_playlists()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var r = Setup(store);

        Assert.Equal(["Bought This Year", "Phone Only"], r.NewDiscoverySongs.Select(s => s.Title));
        Assert.Equal(["Old And Silent"], r.ForgottenFavorites.Select(s => s.Title));   // played recently or too few plays: not forgotten
        Assert.Null(r.ComebackSongs);                                                    // one year of data
    }

    [Fact]
    public void Plan_splits_songs_iTunes_has_from_ones_it_doesnt_and_most_skipped_starts_off()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var plans = RewoundPlaylists.Plan(store, Setup(store));

        Assert.Equal(Enum.GetValues<RewoundPlaylistKind>(), plans.Select(p => p.Kind));
        var discoveries = plans.Single(p => p.Kind == RewoundPlaylistKind.NewDiscoveries);
        Assert.Equal("Rewound · 2026 New Discoveries", discoveries.Name);
        Assert.Equal(["Bought This Year"], discoveries.Songs.Select(s => s.Title));
        Assert.Equal(["Phone Only"], discoveries.NotInITunes.Select(s => s.Title));
        Assert.False(plans.Single(p => p.Kind == RewoundPlaylistKind.MostSkipped).On);
        Assert.All(plans.Where(p => p.Kind != RewoundPlaylistKind.MostSkipped), p => Assert.True(p.On));
        Assert.All(plans, p => Assert.False(p.IsMade));

        RewoundPlaylists.SetOn(store, RewoundPlaylistKind.MostSkipped, true);
        RewoundPlaylists.SetOn(store, RewoundPlaylistKind.Top50, false);
        Assert.Equal([RewoundPlaylistKind.Top50], RewoundPlaylists.Off(store));
    }

    [Fact]
    public void Year_by_month_has_each_song_once()
    {
        var song = new RankedItem(1, "k", "Song", "Band", 10, 30) { TrackId = 7 };
        var report = new WrappedReport
        {
            Year = 2026,
            Period = new Period(D(2026, 1, 1), D(2026, 12, 31), null, 1, null, D(2026, 12, 31)),
            Totals = new Totals(),
            Discovery = new DiscoveryTimeline(),
            ByMonth = [new MonthSummary(2, 30, 10, song, null, false), new MonthSummary(1, 30, 10, song, null, false), new MonthSummary(3, 0, 0, null, null, false)],
        };
        Assert.Equal([7L], RewoundPlaylists.TrackIds(RewoundPlaylistKind.YearByMonth, report));
    }

    [Fact]
    public void First_year_top_50_merges_new_songs_and_older_favorites_by_plays()
    {
        static RankedItem S(long id, int plays) => new(1, $"k{id}", $"Song {id}", "Band", plays, plays * 3) { TrackId = id };
        var report = new WrappedReport
        {
            Year = 2026,
            Mode = "firstYear",
            TopListsFrom = "exact",
            Period = new Period(D(2026, 1, 1), D(2026, 12, 31), null, 1, null, D(2026, 12, 31)),
            Totals = new Totals(),
            Discovery = new DiscoveryTimeline(),
            TopSongs = [S(1, 140), S(2, 30)],
            AllTimeFavorites = [S(3, 355), S(4, 50)],
        };
        Assert.Equal([3L, 1, 4, 2], RewoundPlaylists.TrackIds(RewoundPlaylistKind.Top50, report));
        Assert.Contains("older songs", RewoundPlaylists.About(RewoundPlaylistKind.Top50, report));
    }

    [Fact]
    public void Applied_results_are_recorded_and_a_renamed_playlist_stops_until_recreated()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var report = Setup(store);
        var plan = RewoundPlaylists.Plan(store, report).Single(p => p.Kind == RewoundPlaylistKind.ForgottenFavorites);

        RewoundPlaylists.Record(store, Result(plan, RewoundPlaylistOutcome.Created, dryRun: true, pid: null), D(2026, 12, 6));
        Assert.Empty(store.RewoundPlaylists());                                         // a dry run records nothing

        RewoundPlaylists.Record(store, Result(plan, RewoundPlaylistOutcome.Created, dryRun: false, pid: "ABCDEF0123456789"), D(2026, 12, 6));
        plan = RewoundPlaylists.Plan(store, report).Single(p => p.Kind == RewoundPlaylistKind.ForgottenFavorites);
        Assert.True(plan.IsMade);
        Assert.Equal("ABCDEF0123456789", plan.Row!.ITunesPid);
        Assert.Equal(plan.Songs.Select(s => s.TrackId), plan.Row.TrackIds);

        RewoundPlaylists.Record(store, Result(plan, RewoundPlaylistOutcome.Renamed, dryRun: false, pid: "ABCDEF0123456789"), D(2026, 12, 7));
        plan = RewoundPlaylists.Plan(store, report).Single(p => p.Kind == RewoundPlaylistKind.ForgottenFavorites);
        Assert.True(plan.IsStopped);
        Assert.Equal("renamed", plan.Row!.Stopped);

        RewoundPlaylists.Recreate(store, RewoundPlaylistKind.ForgottenFavorites, 2026);
        plan = RewoundPlaylists.Plan(store, report).Single(p => p.Kind == RewoundPlaylistKind.ForgottenFavorites);
        Assert.Null(plan.Row);
    }

    static RewoundPlaylistResult Result(RewoundPlaylistPlan plan, RewoundPlaylistOutcome outcome, bool dryRun, string? pid) =>
        new(plan, outcome, dryRun, pid, plan.Songs.Count, 0, [], dryRun ? null : plan.Songs.Select(s => s.TrackId).ToList(), null);
}
