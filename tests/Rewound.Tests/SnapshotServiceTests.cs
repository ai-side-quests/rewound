using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Tests.Fixtures;

namespace Rewound.Tests;

public class SnapshotServiceTests
{
    internal static readonly DateTimeOffset T0 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    internal static LibraryTrack Phone(string pid, string title, string artist, int plays, string? sync = null, long ms = 200_000,
        DateTimeOffset? added = null, DateTimeOffset? lastPlayed = null, string album = "Album", int skips = 0) => new()
    {
        Source = LibrarySource.Phone, PhonePid = pid, ITunesPid = sync, Title = title, Artist = artist, Album = album, Genre = "Rock",
        DurationMs = ms, Plays = plays, Skips = skips, DateAdded = added, LastPlayed = lastPlayed,
    };

    internal static LibraryTrack ITunes(string pid, string title, string artist, int plays, long ms = 200_000,
        DateTimeOffset? added = null, DateTimeOffset? lastPlayed = null, string album = "Album") => new()
    {
        Source = LibrarySource.ITunes, ITunesPid = pid, Title = title, Artist = artist, Album = album, Genre = "Rock",
        DurationMs = ms, Plays = plays, DateAdded = added, LastPlayed = lastPlayed,
    };

    internal static LibraryRead Read(LibrarySource source, DateTimeOffset at, params LibraryTrack[] tracks) =>
        new(source, at, tracks, [], "test");

    [Fact]
    public void Pairs_by_sync_id_then_by_name_and_duration()
    {
        var phone = new[]
        {
            Phone("P1", "Renamed On Phone", "A", 5, sync: "I1"),
            Phone("P2", "Same Song", "B (feat. C)", 3, ms: 201_000),
            Phone("P3", "Only On Phone", "D", 1),
            Phone("P4", "Different Length", "E", 1, ms: 300_000),
        };
        var itunes = new[]
        {
            ITunes("I1", "Original Title", "A", 4),
            ITunes("I2", "same song", "B", 3, ms: 199_000),
            ITunes("I3", "Different Length", "E", 1, ms: 200_000),
        };
        var p = SnapshotService.Preview(phone, itunes);
        Assert.Equal(1, p.ById);
        Assert.Equal(1, p.ByName);
        Assert.Equal(2, p.PhoneOnly);
        Assert.Equal(1, p.ITunesOnly);
    }

    [Fact]
    public void Later_snapshots_find_the_same_tracks()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var svc = new SnapshotService(store);

        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0, Phone("P1", "Song", "A", 5, sync: "I1"), Phone("P2", "Other", "B", 2)),
            Read(LibrarySource.ITunes, T0, ITunes("I1", "Song", "A", 5)), device, SnapshotKinds.Manual));
        // Next day: iTunes-only, and the phone-only song is now in iTunes under a new ID: it's matched by name.
        var r = svc.Take(new SnapshotRequest(null, Read(LibrarySource.ITunes, T0.AddDays(1), ITunes("I1", "Song", "A", 7), ITunes("I9", "Other", "B", 3)),
            null, SnapshotKinds.Manual));

        Assert.Equal(0, r.NewTracks);
        Assert.Equal(2, store.Tracks().Count);
        Assert.Equal("I9", store.Tracks().Single(t => t.Title == "Other").ITunesPid);
    }

    [Theory]
    [InlineData(214_000, 214_073, 0, 214_073)]         // live iTunes rounds down: the phone's length is the exact one
    [InlineData(214_000, 0, 214_073, 214_073)]         // the phone wasn't read: keep the exact one already known
    [InlineData(214_000, 214_999, 214_073, 214_999)]   // the phone's is newer than the known one
    [InlineData(206_000, 206_315, 214_073, 206_315)]   // the song was trimmed
    [InlineData(206_000, 214_073, 214_073, 206_000)]   // trimmed in iTunes, not synced yet: not the old length
    [InlineData(214_000, 215_000, 0, 214_000)]         // a whole second apart isn't rounding
    [InlineData(214_000, 213_900, 0, 214_000)]         // nor is a shorter one
    [InlineData(214_080, 214_073, 214_073, 214_080)]   // the XML's own milliseconds stay
    [InlineData(214_000, 0, 0, 214_000)]
    public void Whole_second_lengths_from_iTunes_become_exact(long itunes, long phone, long known, long expected) =>
        Assert.Equal(expected, SnapshotService.ExactLength(itunes, phone, known));

    [Fact]
    public void Song_lengths_dont_depend_on_how_iTunes_was_read()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var svc = new SnapshotService(store);
        LibraryTrack OnPhone() => Phone("P1", "Song", "A", 5, sync: "I1", ms: 200_491);
        long Length() => store.Tracks().Single().DurationMs;

        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0, OnPhone()), Read(LibrarySource.ITunes, T0, ITunes("I1", "Song", "A", 5, ms: 200_000)),
            device, SnapshotKinds.Manual));
        Assert.Equal(200_491, Length());
        svc.Take(new SnapshotRequest(null, Read(LibrarySource.ITunes, T0.AddDays(1), ITunes("I1", "Song", "A", 6, ms: 200_000)), null, SnapshotKinds.Manual));
        Assert.Equal(200_491, Length());
        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0.AddDays(2), OnPhone()), Read(LibrarySource.ITunes, T0.AddDays(2), ITunes("I1", "Song", "A", 6, ms: 200_491)),
            device, SnapshotKinds.Manual));
        Assert.Equal(200_491, Length());
    }

    [Fact]
    public void Keeps_the_earliest_added_and_purchased_dates()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var bought = new DateTimeOffset(2026, 6, 19, 9, 0, 0, TimeSpan.Zero);
        var phone = Phone("P1", "Song", "A", 140, sync: "I1", added: bought.AddMinutes(1)) with { DatePurchased = bought };
        new SnapshotService(store).Take(new SnapshotRequest(Read(LibrarySource.Phone, T0, phone),
            Read(LibrarySource.ITunes, T0, ITunes("I1", "Song", "A", 140, added: T0.AddHours(-2))), device, SnapshotKinds.Manual));
        var t = Assert.Single(store.Tracks());
        Assert.Equal(bought, t.Owned);
    }

    [Fact]
    public void Notices_a_whole_phone_reset()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var svc = new SnapshotService(store);
        var before = Enumerable.Range(1, 20).Select(i => Phone($"P{i}", $"Song {i}", "A", 10 + i)).ToArray();
        var after = Enumerable.Range(1, 20).Select(i => Phone($"P{i}", $"Song {i}", "A", i < 15 ? 0 : 10 + i)).ToArray();
        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0, before), null, device, SnapshotKinds.Manual));
        var r = svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0.AddDays(1), after), null, device, SnapshotKinds.Manual));

        Assert.NotNull(r.Reset);
        Assert.Single(store.ResetEvents());
        Assert.Contains(r.Warnings, w => w.Contains("restored or replaced"));
    }

    [Fact]
    public void A_normal_day_is_not_a_reset()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var svc = new SnapshotService(store);
        var day1 = Enumerable.Range(1, 20).Select(i => Phone($"P{i}", $"Song {i}", "A", 10 + i)).ToArray();
        var day2 = Enumerable.Range(1, 20).Select(i => Phone($"P{i}", $"Song {i}", "A", 12 + i)).ToArray();
        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0, day1), null, device, SnapshotKinds.Manual));
        Assert.Null(svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, T0.AddDays(1), day2), null, device, SnapshotKinds.Manual)).Reset);
    }

    [Fact]
    public void Saves_playlist_membership_as_track_ids()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var read = new LibraryRead(LibrarySource.Phone, T0, [Phone("P1", "Jingle", "A", 5), Phone("P2", "Other", "B", 2)],
            [new LibraryPlaylist("Christmas", null, ["P1"])], "test");
        new SnapshotService(store).Take(new SnapshotRequest(read, null, device, SnapshotKinds.Manual));
        var pl = Assert.Single(store.LatestPlaylists());
        Assert.Equal("Christmas", pl.Name);
        Assert.Equal([store.Tracks().Single(t => t.Title == "Jingle").Id], pl.TrackIds);
    }
}
