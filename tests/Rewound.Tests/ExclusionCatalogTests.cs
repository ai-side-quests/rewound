using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class ExclusionCatalogTests
{
    static RewoundStore Seed(TempFolder tmp)
    {
        var store = RewoundStore.Open(tmp.Path);
        var device = store.AddDevice("UDID-1", "Test iPhone", T0);
        var read = new LibraryRead(LibrarySource.Phone, T0,
            [Phone("P1", "Jingle Bells", "Xmas Band", 5), Phone("P2", "Silent Night", "Xmas Band", 2), Phone("P3", "Rock On", "Band", 9)],
            [new LibraryPlaylist("Christmas", null, ["P1", "P2"]), new LibraryPlaylist("Road Trip", null, ["P3"]),
             new LibraryPlaylist("Rewound · 2026 Top 50", null, ["P3"])], "test");
        new SnapshotService(store).Take(new SnapshotRequest(read, null, device, SnapshotKinds.Manual));
        return store;
    }

    [Fact]
    public void Finds_playlists_but_not_rewounds_own()
    {
        using var tmp = new TempFolder();
        using var store = Seed(tmp);
        var c = ExclusionCatalog.Load(store);

        var hit = Assert.Single(c.Search(ExclusionKinds.Playlist, "christ"));
        Assert.Equal("Christmas", hit.Value);
        Assert.Equal(2, hit.Songs);
        Assert.Empty(c.Search(ExclusionKinds.Playlist, "Rewound"));
        Assert.Empty(c.Search(ExclusionKinds.Playlist, "  "));
    }

    [Fact]
    public void Finds_artists_and_songs_with_what_to_store()
    {
        using var tmp = new TempFolder();
        using var store = Seed(tmp);
        var c = ExclusionCatalog.Load(store);

        var artist = c.Search(ExclusionKinds.Artist, "band");
        Assert.Equal(["Band", "Xmas Band"], artist.Select(a => a.Value));
        Assert.Equal(2, artist.Single(a => a.Value == "Xmas Band").Songs);

        var song = Assert.Single(c.Search(ExclusionKinds.Track, "jingle"));
        Assert.Equal(store.Tracks().Single(t => t.Title == "Jingle Bells").Key, song.Value);
        Assert.Equal("Xmas Band – Jingle Bells", song.Display);
        Assert.Equal(2, c.Search(ExclusionKinds.Track, "xmas").Count);
    }

    [Fact]
    public void Leaves_out_what_is_already_excluded_and_describes_it()
    {
        using var tmp = new TempFolder();
        using var store = Seed(tmp);
        store.AddExclusion(ExclusionKinds.Playlist, "Christmas");
        store.AddExclusion(ExclusionKinds.Artist, "xmas band");
        store.AddExclusion(ExclusionKinds.Playlist, "Gone");
        var c = ExclusionCatalog.Load(store);

        Assert.Empty(c.Search(ExclusionKinds.Playlist, "Christmas"));
        Assert.Equal(["Band"], c.Search(ExclusionKinds.Artist, "band").Select(a => a.Value));
        Assert.Equal(3, c.Current.Count);
        Assert.Equal("2 songs", c.Current.Single(e => e.Value == "Christmas").Detail);
        Assert.Equal(2, c.Current.Single(e => e.Kind == ExclusionKinds.Artist).Songs);
        Assert.Equal("Not seen in a snapshot yet", c.Current.Single(e => e.Value == "Gone").Detail);
    }
}
