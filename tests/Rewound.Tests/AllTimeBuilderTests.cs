using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class AllTimeBuilderTests
{
    static DateTimeOffset D(int y, int m, int d) => new(y, m, d, 12, 0, 0, TimeSpan.Zero);

    static void Snap(RewoundStore store, DeviceRow device, DateTimeOffset at, params LibraryTrack[] tracks) =>
        new SnapshotService(store).Take(new SnapshotRequest(Read(LibrarySource.Phone, at, tracks), null, device, SnapshotKinds.Manual));

    static AllTimeReport Build(RewoundStore store) =>
        new AllTimeBuilder(store).Build(new AllTimeOptions { TimeZone = TimeZoneInfo.Utc, Now = D(2028, 1, 2) });

    static (TempFolder, RewoundStore, DeviceRow) New()
    {
        var tmp = new TempFolder();
        var store = RewoundStore.Open(tmp.Path);
        return (tmp, store, store.AddDevice("U", "Phone", D(2025, 12, 1)));
    }

    [Fact]
    public void Counts_every_play_the_counters_remember_including_removed_songs()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        Snap(store, dev, D(2026, 12, 30), Phone("A", "Alpha", "Band A", 100, added: D(2020, 5, 1)), Phone("B", "Beta", "Band B", 40, added: D(2021, 5, 1)));
        Snap(store, dev, D(2027, 12, 30), Phone("A", "Alpha", "Band A", 130, added: D(2020, 5, 1)));

        var r = Build(store);
        Assert.Equal("allTime", r.Kind);
        Assert.Equal(170, r.Totals.Plays);
        Assert.Equal((2, 2), (r.Totals.Songs, r.Totals.Artists));
        Assert.Equal(Math.Round(170 * 200_000 / 60000.0, 1), r.Totals.Minutes);
        Assert.Equal([("Alpha", 130), ("Beta", 40)], r.TopSongs.Select(s => (s.Title, s.Plays)));
        Assert.Equal("1 song · found in 2020", r.TopArtists[0].Subtitle);
    }

    [Fact]
    public void Copies_of_a_song_are_one_song_and_copied_plays_count_once()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        // The old copy had 64 plays; it was bought again on another album and took over the count, then got 3 more plays.
        Snap(store, dev, D(2026, 6, 1), Phone("O", "Song", "Band", 64, added: D(2020, 1, 1), lastPlayed: D(2025, 1, 1), album: "Old"));
        Snap(store, dev, D(2026, 12, 1), Phone("N", "Song", "Band", 64, added: D(2026, 11, 1), lastPlayed: D(2025, 1, 1), album: "New"));
        Snap(store, dev, D(2026, 12, 20), Phone("N", "Song", "Band", 67, added: D(2026, 11, 1), lastPlayed: D(2026, 12, 19), album: "New"));

        var r = Build(store);
        var song = Assert.Single(r.TopSongs);
        Assert.Equal(67, song.Plays);
        Assert.Equal(67, r.Totals.Plays);
        Assert.Equal(1, r.Totals.Songs);
        Assert.Equal(67, r.TopArtists.Single().Plays);
        Assert.Equal(67, r.TopAlbums.Sum(a => a.Plays));
    }

    [Fact]
    public void Plays_copied_from_a_copy_that_was_never_seen_are_kept()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        Snap(store, dev, D(2026, 12, 1), Phone("N", "Song", "Band", 64, added: D(2026, 11, 1), lastPlayed: D(2025, 1, 1)));
        Snap(store, dev, D(2026, 12, 20), Phone("N", "Song", "Band", 67, added: D(2026, 11, 1), lastPlayed: D(2026, 12, 19)));
        Assert.Equal(67, Build(store).TopSongs.Single().Plays);
    }

    [Fact]
    public void Finds_go_by_year_with_the_quiet_years_in_between()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        Snap(store, dev, D(2026, 12, 1),
            Phone("1", "First", "Band A", 10, added: D(2023, 2, 1)),
            Phone("2", "Second", "Band A", 50, added: D(2025, 2, 1)),        // an artist found in 2023 isn't new in 2025
            Phone("3", "Third", "Band B", 20, added: D(2025, 3, 1)),
            Phone("4", "Unplayed", "Band C", 0, added: D(2025, 4, 1)));

        var f = Build(store).Finds;
        Assert.Equal([2023, 2024, 2025, 2026], f.Select(x => x.Year));
        Assert.Equal([1, 0, 3, 0], f.Select(x => x.NewSongs));
        Assert.Equal([1, 0, 2, 0], f.Select(x => x.NewArtists));
        Assert.Equal("Second", f[2].BestSong!.Title);
        Assert.Equal(["Band B"], f[2].TopArtists);                            // never played: counted, not named
        Assert.Null(f[1].BestSong);
    }

    [Fact]
    public void A_library_that_arrived_in_one_day_isnt_a_year_of_finds()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        var moved = Enumerable.Range(0, 60).Select(i => Phone($"M{i}", $"Moved {i}", $"Band {i % 30}", 5, added: D(2019, 3, 9)));
        Snap(store, dev, D(2026, 12, 1), [.. moved,
            Phone("L", "Later", "Band 1", 9, added: D(2024, 1, 5)),              // the artist was there already
            Phone("N", "New", "New Band", 8, added: D(2024, 2, 5))]);

        var r = Build(store);
        Assert.Equal([new MassAddition(new DateOnly(2019, 3, 9), 60)], r.MassAdditions);
        Assert.Equal((2024, 2, 1), (r.Finds[0].Year, r.Finds[0].NewSongs, r.Finds[0].NewArtists));
        Assert.Equal("Later", r.Finds[0].BestSong!.Title);
        Assert.Equal("3 songs · since 2019 or before", r.TopArtists.Single(a => a.Title == "Band 1").Subtitle);
        Assert.Contains(r.Notes, n => n.Contains("60 on 03/09/2019"));
    }

    [Fact]
    public void Buying_a_lot_of_albums_in_a_day_is_still_finding_them()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        Snap(store, dev, D(2026, 12, 1), [.. Enumerable.Range(0, 60).Select(i => Phone($"M{i}", $"Song {i}", $"Band {i % 5}", 5, added: D(2024, 12, 17)))]);
        var r = Build(store);
        Assert.Empty(r.MassAdditions);
        Assert.Equal(60, r.Finds[0].NewSongs);
    }

    [Fact]
    public void Recorded_years_match_their_own_rewinds()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        Snap(store, dev, D(2026, 12, 30), Phone("A", "Alpha", "Band A", 100, added: D(2020, 5, 1)), Phone("N", "New", "Band N", 7, added: D(2026, 5, 1)));
        Snap(store, dev, D(2027, 10, 1), Phone("A", "Alpha", "Band A", 130, added: D(2020, 5, 1)), Phone("N", "New", "Band N", 9, added: D(2026, 5, 1)));

        var y = Build(store).Years;
        Assert.Equal([2026, 2027], y.Select(x => x.Year));
        Assert.Equal((true, false, 7), (y[0].FirstYear, y[0].SoFar, y[0].Plays));   // first year: only what was added in it
        Assert.Null(y[0].TopSong);                                                    // too few new songs for a list of that year's
        Assert.Equal((false, true, 32), (y[1].FirstYear, y[1].SoFar, y[1].Plays));
        Assert.Equal("Alpha", y[1].TopSong!.Title);
    }

    [Fact]
    public void Exclusions_leave_songs_out_of_everything()
    {
        var (tmp, store, dev) = New();
        using var _ = tmp; using var __ = store;
        Snap(store, dev, D(2026, 12, 1), Phone("A", "Alpha", "Band A", 100, added: D(2024, 5, 1)), Phone("B", "Beta", "Band B", 40, added: D(2025, 5, 1)));
        store.AddExclusion(ExclusionKinds.Artist, "Band A");
        var r = Build(store);
        Assert.Equal(["Beta"], r.TopSongs.Select(s => s.Title));
        Assert.Equal(40, r.Totals.Plays);
        Assert.Equal(2025, r.Finds[0].Year);
        Assert.Equal(1, r.LeftOutSongs);
    }
}
