using System.Text.Json;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class WrappedBuilderTests
{
    static DateTimeOffset D(int y, int m, int d) => new(y, m, d, 12, 0, 0, TimeSpan.Zero);

    static void Snap(RewoundStore store, DeviceRow device, DateTimeOffset at, params LibraryTrack[] tracks) =>
        new SnapshotService(store).Take(new SnapshotRequest(Read(LibrarySource.Phone, at, tracks), null, device, SnapshotKinds.Manual));

    static WrappedReport Build(RewoundStore store, int year, TimeZoneInfo? tz = null) =>
        new WrappedBuilder(store).Build(new WrappedOptions { Year = year, TimeZone = tz ?? TimeZoneInfo.Utc, Now = D(2027, 1, 2) });

    static readonly DateTimeOffset LongAgo = D(2020, 1, 1);

    [Fact]
    public void Year_mode_counts_plays_between_the_new_years_snapshot_and_the_end()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2025, 12, 1));
        Snap(store, dev, D(2025, 12, 30), Phone("A", "Alpha", "Band A", 10, added: LongAgo), Phone("B", "Beta", "Band B", 5, added: LongAgo));
        Snap(store, dev, D(2026, 6, 30), Phone("A", "Alpha", "Band A", 30, added: LongAgo), Phone("B", "Beta", "Band B", 5, added: LongAgo),
            Phone("C", "Gamma", "New Band", 12, added: D(2026, 3, 1)));
        Snap(store, dev, D(2026, 12, 31), Phone("A", "Alpha", "Band A", 40, added: LongAgo), Phone("B", "Beta", "Band B", 25, added: LongAgo),
            Phone("C", "Gamma", "New Band", 20, added: D(2026, 3, 1)));

        var r = Build(store, 2026);
        Assert.Equal("year", r.Mode);
        Assert.Equal(30 + 20 + 20, r.Totals.Plays);
        Assert.Equal(["Alpha", "Beta", "Gamma"], r.TopSongs.Select(s => s.Title).Take(3).OrderBy(x => x));
        Assert.Equal("Alpha", r.TopSongs[0].Title);
        Assert.Equal(30, r.TopSongs[0].Plays);
        Assert.Equal(Math.Round(70 * 200_000 / 60000.0, 1), r.Totals.Minutes);
        Assert.Equal(["New Band"], r.NewDiscoveries.Select(a => a.Title));
        Assert.Equal(["Gamma"], r.BestNewAdditions.Select(s => s.Title));
        Assert.Equal(70, r.ByMonth.Sum(m => m.Plays));                      // months add up to the total
        Assert.True(r.ByMonth[0].Plays > 0);                                 // 12/30-12/31 of last year counts as January
        Assert.Null(r.Comebacks);                                            // only one year of data
    }

    [Fact]
    public void First_year_mode_counts_new_songs_exactly_and_older_songs_all_time()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2026, 12, 5));
        Snap(store, dev, D(2026, 12, 5),
            Phone("N", "Bought This Year", "Band", 140, added: D(2026, 6, 19)),
            Phone("O", "Old Favorite", "Other", 355, added: LongAgo, lastPlayed: D(2026, 11, 30)),
            Phone("S", "Old And Silent", "Other", 90, added: LongAgo, lastPlayed: D(2024, 1, 1)));

        var r = Build(store, 2026);
        Assert.Equal("firstYear", r.Mode);
        Assert.Equal(140, r.Totals.Plays);                                   // never adds all-time plays to "this year"
        Assert.Equal(["Old Favorite"], r.AllTimeFavorites!.Select(s => s.Title));
        Assert.Equal(Math.Round(355 * 200_000 / 60000.0, 1), r.Totals.AllTimeMinutesOfOlderSongs);
        Assert.Equal("allTime", r.TopListsFrom);                             // one new song can't fill the top 10
        Assert.Contains(r.Notes, n => n.Contains("started counting"));
        Assert.Equal(0, r.ByMonth.Take(5).Sum(m => m.Plays));                // nothing before it was bought
        Assert.True(r.ByMonth[6].Estimated);
        Assert.Equal(6, r.Discovery.BiggestMonth!.Month);
    }

    [Fact]
    public void A_rebought_songs_copied_plays_are_all_time_plays_but_not_an_obsession()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2026, 12, 5));
        // Bought again on 12/05: iTunes put the old copy's 64 plays (the last one in 2025) on it a day later.
        Snap(store, dev, D(2026, 12, 6), Phone("R", "Bought Again", "Band", 0, added: D(2026, 12, 5)),
            Phone("P", "Played", "Band", 30, added: D(2026, 11, 1), lastPlayed: D(2026, 12, 4)));
        Snap(store, dev, D(2026, 12, 7), Phone("R", "Bought Again", "Band", 64, added: D(2026, 12, 5), lastPlayed: D(2025, 3, 7)),
            Phone("P", "Played", "Band", 30, added: D(2026, 11, 1), lastPlayed: D(2026, 12, 4)));
        Snap(store, dev, D(2026, 12, 22), Phone("R", "Bought Again", "Band", 64, added: D(2026, 12, 5), lastPlayed: D(2025, 3, 7)),
            Phone("P", "Played", "Band", 30, added: D(2026, 11, 1), lastPlayed: D(2026, 12, 4)));

        var r = Build(store, 2026);
        Assert.Equal(["Played"], r.MostObsessed.Select(o => o.Title));
        Assert.Equal(30, r.Totals.Plays);
        Assert.Equal(["Bought Again"], r.ForgottenFavorites.Select(s => s.Title));
        Assert.Equal(64, r.ForgottenFavorites[0].Plays);
    }

    [Fact]
    public void Most_obsessed_is_plays_per_day_owned()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2026, 12, 5));
        Snap(store, dev, D(2026, 12, 5),
            Phone("N", "Five Months", "Band", 140, added: D(2026, 6, 19)),
            Phone("O", "Ten Years", "Band", 140, added: D(2016, 12, 5)),
            Phone("T", "Too New", "Band", 50, added: D(2026, 11, 28)));
        var r = Build(store, 2026);
        Assert.Equal(["Five Months", "Ten Years"], r.MostObsessed.Select(o => o.Title));
        Assert.Equal(169, r.MostObsessed[0].DaysOwned);
    }

    [Fact]
    public void Exclusions_leave_songs_out_everywhere()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2025, 12, 1));
        Snap(store, dev, D(2025, 12, 30), Phone("A", "Jingle", "Xmas Band", 0, added: LongAgo), Phone("B", "Song", "Band", 0, added: LongAgo));
        Snap(store, dev, D(2026, 12, 30), Phone("A", "Jingle", "Xmas Band", 50, added: LongAgo), Phone("B", "Song", "Band", 10, added: LongAgo));
        store.AddExclusion(ExclusionKinds.Artist, "xmas band");

        var r = Build(store, 2026);
        Assert.Equal(10, r.Totals.Plays);
        Assert.DoesNotContain(r.TopArtists, a => a.Title == "Xmas Band");
        Assert.Equal(["Xmas Band"], r.LeftOut);
        Assert.Equal(1, r.LeftOutSongs);
        Assert.Contains(r.Notes, n => n.Contains("Left out, as set in Settings: Xmas Band (1 song)"));
    }

    [Fact]
    public void Marks_rank_changes_against_last_years_finalized_rewind()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2025, 1, 1));
        Snap(store, dev, D(2025, 1, 1), Phone("A", "Alpha", "A", 0, added: LongAgo), Phone("B", "Beta", "B", 0, added: LongAgo), Phone("C", "Gamma", "C", 0, added: LongAgo));
        Snap(store, dev, D(2026, 1, 1), Phone("A", "Alpha", "A", 20, added: LongAgo), Phone("B", "Beta", "B", 10, added: LongAgo), Phone("C", "Gamma", "C", 0, added: LongAgo));
        var last = Build(store, 2025);
        store.SaveReport(new ReportRow(2025, last.GeneratedAt, true, JsonSerializer.Serialize(last, WrappedBuilder.Json)));
        store.FinalizeReport(2025, last.GeneratedAt);
        Snap(store, dev, D(2026, 12, 31), Phone("A", "Alpha", "A", 25, added: LongAgo), Phone("B", "Beta", "B", 40, added: LongAgo), Phone("C", "Gamma", "C", 3, added: LongAgo));

        var r = Build(store, 2026);
        Assert.Equal("Beta", r.TopSongs[0].Title);
        Assert.Equal(2, r.TopSongs[0].PreviousRank);
        Assert.True(r.TopSongs.Single(s => s.Title == "Gamma").IsNew);
        Assert.NotNull(r.Totals.MinutesChangePercent);
    }

    [Fact]
    public async Task Spreads_plays_across_a_daylight_saving_change_without_hanging()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        var dev = store.AddDevice("U", "Phone", D(2025, 12, 1));
        Snap(store, dev, D(2025, 12, 31), Phone("A", "Alpha", "A", 0, added: LongAgo));
        Snap(store, dev, D(2026, 10, 20), Phone("A", "Alpha", "A", 10, added: LongAgo));
        Snap(store, dev, D(2026, 11, 20), Phone("A", "Alpha", "A", 41, added: LongAgo));   // spans 11/01/2026

        var r = await Task.Run(() => Build(store, 2026, pacific)).WaitAsync(TimeSpan.FromSeconds(10));   // throws if it hangs
        Assert.Equal(41, r.Totals.Plays);
        Assert.Equal(41, r.ByMonth.Sum(m => m.Plays));
        Assert.True(r.ByMonth[10].Plays > 0);                        // November got its share
    }

    [Fact]
    public void Splits_a_gap_between_months_by_days()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2025, 12, 1));
        static DateTimeOffset Midnight(int m, int d) => new(2026, m, d, 0, 0, 0, TimeSpan.Zero);
        Snap(store, dev, Midnight(1, 1), Phone("A", "Alpha", "A", 0, added: LongAgo));
        Snap(store, dev, Midnight(2, 1), Phone("A", "Alpha", "A", 31, added: LongAgo));
        Snap(store, dev, Midnight(3, 3), Phone("A", "Alpha", "A", 61, added: LongAgo));   // 28 Feb days + 2 March days: 30 plays

        var r = Build(store, 2026);
        Assert.Equal(31, r.ByMonth[0].Plays);
        Assert.Equal(28, r.ByMonth[1].Plays);
        Assert.Equal(2, r.ByMonth[2].Plays);
        Assert.True(r.ByMonth[1].Estimated);
    }
}
