using Rewound.Core.Library;
using Rewound.Core.Playlists;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class DroppedSongsTests
{
    const string Holidays = "Holidays";

    /// <summary>A phone and an iTunes library with one playlist, and a snapshot of both at each step.</summary>
    sealed class Bench : IDisposable
    {
        readonly TempFolder _tmp = new();
        readonly DeviceRow _device;
        int _day;

        public Bench()
        {
            Store = RewoundStore.Open(_tmp.Path);
            _device = Store.AddDevice("U", "Phone", T0);
        }

        public RewoundStore Store { get; }

        /// <summary>Old is linked from the start; Bought was bought on the phone, linked only when said.</summary>
        public SnapshotRow Snap(string[] onPhone, string[]? inITunes, bool boughtLinked, string playlist = Holidays, bool boughtOnPhone = true)
        {
            var at = T0.AddDays(_day++);
            LibraryTrack[] phone = [Phone("P1", "Old", "A", 5, sync: "00000000000000A1"), Phone("P2", "Bought", "B", 2, sync: boughtLinked ? "00000000000000B2" : null),
                                    Phone("P3", "Other", "C", 1, sync: "00000000000000C3")];
            if (!boughtOnPhone) phone = [.. phone.Where(t => t.PhonePid != "P2")];
            LibraryTrack[] itunes = [ITunes("00000000000000A1", "Old", "A", 5), ITunes("00000000000000B2", "Bought", "B", 0), ITunes("00000000000000C3", "Other", "C", 1)];
            LibraryPlaylist List(string[] ids) => new(playlist, "X", ids);
            return new SnapshotService(Store).Take(new SnapshotRequest(
                Read(LibrarySource.Phone, at, phone) with { Playlists = [List(onPhone)] },
                inITunes is null ? null : Read(LibrarySource.ITunes, at, itunes) with { Playlists = [List(inITunes)] },
                _device, SnapshotKinds.Manual)).Snapshot;
        }

        public void Sql(string sql)
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Store.DatabasePath};Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public void Dispose() { Store.Dispose(); _tmp.Dispose(); }
    }

    const string Old = "00000000000000A1", Bought = "00000000000000B2";

    [Fact]
    public void Finds_a_song_bought_on_the_phone_that_a_sync_took_out()
    {
        using var b = new Bench();
        var before = b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        Assert.Empty(DroppedSongs.Find(b.Store));                        // not lost yet
        var after = b.Snap(["P1"], [Old], boughtLinked: true);           // the sync linked it, and dropped it

        var d = Assert.Single(DroppedSongs.Find(b.Store));
        Assert.Equal((Holidays, "Bought", Bought), (d.Playlist, d.Song.Title, d.Song.ITunesPid));
        Assert.Equal((before.Id, after.Id), (d.LastIn.Id, d.GoneBy.Id));
    }

    [Fact]
    public void Still_found_when_the_sync_left_it_unlinked_and_after_more_snapshots()
    {
        using var b = new Bench();
        b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        var after = b.Snap(["P1"], [Old], boughtLinked: false);
        b.Snap(["P1"], null, boughtLinked: false);
        b.Snap(["P1"], [Old], boughtLinked: true);
        Assert.Equal(after.Id, Assert.Single(DroppedSongs.Find(b.Store)).GoneBy.Id);
    }

    [Fact]
    public void A_linked_song_the_user_took_out_is_left_alone()
    {
        using var b = new Bench();
        b.Snap(["P1", "P2"], [Old], boughtLinked: true);                 // added on the phone, not synced yet
        b.Snap(["P2"], [Old], boughtLinked: true);                       // Old, which iTunes has in the playlist, taken out
        b.Snap(["P3"], [Old], boughtLinked: true);                       // and Bought, which it never had
        Assert.Empty(DroppedSongs.Find(b.Store));
    }

    [Fact]
    public void A_song_deleted_from_the_phone_was_not_dropped_by_a_sync()
    {
        using var b = new Bench();
        b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        b.Snap(["P1"], [Old], boughtLinked: false, boughtOnPhone: false);
        Assert.Empty(DroppedSongs.Find(b.Store));
    }

    [Fact]
    public void A_song_iTunes_had_in_the_playlist_was_taken_out_by_the_user()
    {
        using var b = new Bench();
        b.Snap(["P1", "P2"], [Old, Bought], boughtLinked: false);        // added in iTunes too
        b.Snap(["P1"], [Old], boughtLinked: false);
        Assert.Empty(DroppedSongs.Find(b.Store));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Not_listed_once_it_is_back_on_either_side(bool onPhone)
    {
        using var b = new Bench();
        b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        b.Snap(["P1"], [Old], boughtLinked: true);
        b.Snap(onPhone ? ["P1", "P2"] : ["P1"], onPhone ? [Old] : [Old, Bought], boughtLinked: true);
        Assert.Empty(DroppedSongs.Find(b.Store));
    }

    [Fact]
    public void A_handled_loss_is_not_listed_but_a_later_one_is()
    {
        using var b = new Bench();
        b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        b.Snap(["P1"], [Old], boughtLinked: false);
        DroppedSongs.Handle(b.Store, DroppedSongs.Find(b.Store));
        Assert.Empty(DroppedSongs.Find(b.Store));

        b.Snap(["P1", "P2"], [Old], boughtLinked: false);                // added on the phone again
        b.Snap(["P1"], [Old], boughtLinked: true);
        Assert.Single(DroppedSongs.Find(b.Store));
    }

    [Fact]
    public void Rewounds_own_playlists_and_ones_that_are_gone_are_left_out()
    {
        using var b = new Bench();
        const string ours = "Rewound · 2026 Top 50";
        b.Store.SaveRewoundPlaylist(new RewoundPlaylistRow("Top50", 2026, ours, "X", T0, [], null));
        b.Snap(["P1", "P2"], [Old], boughtLinked: false, playlist: ours);
        b.Snap(["P1"], [Old], boughtLinked: true, playlist: ours);
        Assert.Empty(DroppedSongs.Find(b.Store));

        b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        b.Snap(["P1"], [Old], boughtLinked: true, playlist: "Another");  // Holidays isn't on the phone any more
        Assert.Empty(DroppedSongs.Find(b.Store));
    }

    [Fact]
    public void Older_snapshots_ask_the_phone_copy_and_say_nothing_without_it()
    {
        using var b = new Bench();
        var before = b.Snap(["P1", "P2"], [Old], boughtLinked: false);
        b.Snap(["P1"], [Old], boughtLinked: true);
        b.Sql("UPDATE observation SET phone_linked = NULL");             // as recorded before schema 5

        Assert.Empty(DroppedSongs.Find(b.Store));                        // its phone copy is gone
        Assert.Single(DroppedSongs.Find(b.Store, s => s.Id == before.Id ? new HashSet<string> { "P1", "P3" } : null));
        Assert.Empty(DroppedSongs.Find(b.Store, _ => new HashSet<string> { "P1", "P2", "P3" }));
    }

    [Fact]
    public void Snapshots_record_whether_the_phone_song_is_linked()
    {
        using var b = new Bench();
        var s = b.Snap(["P1"], [Old], boughtLinked: false);
        var tracks = b.Store.Tracks().ToDictionary(t => t.Title, t => t.Id);
        var rows = b.Store.Observations(s.Id).ToDictionary(o => o.TrackId, o => o.PhoneLinked);
        Assert.True(rows[tracks["Old"]]);
        Assert.False(rows[tracks["Bought"]]);
    }

    [Fact]
    public void A_version_4_profile_is_upgraded_and_keeps_its_plays()
    {
        using var b = new Bench();
        var s = b.Snap(["P1"], [Old], boughtLinked: false);
        b.Sql("ALTER TABLE observation DROP COLUMN phone_linked; PRAGMA user_version = 4;");
        using var again = RewoundStore.Open(b.Store.DataFolder);
        var rows = again.Observations(s.Id);
        Assert.Equal([1, 2, 5], rows.Select(o => o.PhonePlays!.Value).Order());
        Assert.All(rows, o => Assert.Null(o.PhoneLinked));
    }

    [Fact]
    public void Names_the_playlists()
    {
        var snap = new SnapshotRow(1, T0, SnapshotSources.Both, 1, SnapshotKinds.Manual, null);
        string Names(params string[] playlists) =>
            DroppedSongs.PlaylistNames(playlists.Select((p, i) => new DroppedSong(p, new PlaylistSong(i, null, "T", "A"), snap, snap)));
        Assert.Equal("\"A\"", Names("A", "A"));
        Assert.Equal("\"A\" and \"B\"", Names("A", "B"));
        Assert.Equal("\"A\", \"B\" and \"C\"", Names("A", "B", "C"));
        Assert.Equal("\"A\", \"B\" and 2 more playlists", Names("A", "B", "C", "D"));
    }
}
