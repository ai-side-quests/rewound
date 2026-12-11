using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Sync;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class PlayPushTests
{
    static PlayPushPlan Plan(RewoundStore store, LibraryRead phone)
    {
        var snapshot = store.Snapshots().OrderBy(s => s.TakenAt).Last();
        return PlayPushPlanner.Plan(store, snapshot, phone.Tracks.ToDictionary(t => t.PhonePid!));
    }

    [Fact]
    public void Only_songs_iTunes_cant_update_itself_are_pushed()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var played = T0.AddHours(-3);
        var phone = Read(LibrarySource.Phone, T0,
            Phone("P1", "Linked", "A", 20, sync: "0000000000000011"),                     // the same item as iTunes' song
            Phone("P2", "Bought On Phone", "B", 140, lastPlayed: played),                // not linked: paired by name
            Phone("P3", "ITunes Ahead", "C", 5),
            Phone("P4", "Only On Phone", "D", 9));
        var itunes = Read(LibrarySource.ITunes, T0,
            ITunes("0000000000000011", "Linked", "A", 15),
            ITunes("00000000000000B2", "Bought On Phone", "B", 0),
            ITunes("00000000000000C3", "ITunes Ahead", "C", 7));
        new SnapshotService(store).Take(new SnapshotRequest(phone, itunes, device, SnapshotKinds.Manual));

        var plan = Plan(store, phone);

        var item = Assert.Single(plan.Items);
        Assert.Equal("Bought On Phone", item.Title);
        Assert.Equal("00000000000000B2", item.ITunesPid);
        Assert.Equal((0, 140), (item.ITunesPlays, item.PhonePlays));
        Assert.Equal(played, item.LastPlayed);
        Assert.Equal(1, plan.Linked);            // "Linked": iTunes' own sync adds its plays
        Assert.Empty(plan.Held);
    }

    [Fact]
    public void A_song_with_plays_Rewound_threw_out_is_held_back()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var svc = new SnapshotService(store);
        // A damaged song "played" 391 times in an hour, on a phone copy iTunes doesn't see as its own.
        svc.Take(new SnapshotRequest(
            Read(LibrarySource.Phone, T0, Phone("P1", "Broken", "A", 9, ms: 266_000, lastPlayed: T0.AddDays(-30))),
            Read(LibrarySource.ITunes, T0, ITunes("00000000000000A1", "Broken", "A", 9, ms: 266_000)), device, SnapshotKinds.Manual));
        var phone = Read(LibrarySource.Phone, T0.AddHours(2), Phone("P1", "Broken", "A", 400, ms: 266_000, lastPlayed: T0.AddHours(1)));
        svc.Take(new SnapshotRequest(phone,
            Read(LibrarySource.ITunes, T0.AddHours(2), ITunes("00000000000000A1", "Broken", "A", 0, ms: 266_000)), device, SnapshotKinds.Manual));

        var plan = Plan(store, phone);

        Assert.Empty(plan.Items);
        var held = Assert.Single(plan.Held);
        Assert.Equal((0, 400), (held.ITunesPlays, held.PhonePlays));
        Assert.Contains("more plays than could fit", held.Reason);
    }

    [Fact]
    public void The_plan_needs_a_snapshot_of_both_sides_and_its_phone_copy()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        Assert.Throws<InvalidOperationException>(() => PlayPushPlanner.Plan(store));

        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        new SnapshotService(store).Take(new SnapshotRequest(
            Read(LibrarySource.Phone, T0, Phone("P1", "Song", "A", 3)),
            Read(LibrarySource.ITunes, T0, ITunes("00000000000000A1", "Song", "A", 1)), device, SnapshotKinds.Manual));
        var e = Assert.Throws<InvalidOperationException>(() => PlayPushPlanner.Plan(store));   // its pull isn't saved
        Assert.Contains("is gone", e.Message);
    }

    [Fact]
    public void A_snapshot_finds_the_phone_copy_it_was_taken_from()
    {
        using var tmp = new TempFolder();
        var at = new DateTimeOffset(2026, 12, 9, 20, 11, 21, TimeSpan.FromHours(-8)).ToLocalTime();
        foreach (var name in new[] { at.AddMinutes(-30).ToString("yyyy-MM-dd_HHmmss"), at.ToString("yyyy-MM-dd_HHmmss"), "2026-12-05_225218-imported" })
        {
            Directory.CreateDirectory(Path.Combine(tmp.Path, "pulls", name));
            File.WriteAllText(Path.Combine(tmp.Path, "pulls", name, "MediaLibrary.sqlitedb"), "");
        }
        Assert.EndsWith(at.ToString("yyyy-MM-dd_HHmmss"), PlayPushPlanner.PullFor(tmp.Path, at.AddSeconds(1)));
        Assert.Null(PlayPushPlanner.PullFor(tmp.Path, at.AddHours(3)));
    }

    [Theory]
    [InlineData("CDE209AAE4E8589A", unchecked((int)0xCDE209AA), unchecked((int)0xE4E8589A))]
    [InlineData("0000000100000002", 1, 2)]
    public void Persistent_ids_split_into_COM_halves(string pid, int high, int low) =>
        Assert.Equal((high, low), ITunesPlayWriter.Split(pid));
}
