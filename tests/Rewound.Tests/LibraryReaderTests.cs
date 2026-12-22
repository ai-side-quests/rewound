using Rewound.Core.Library;
using Rewound.Tests.Fixtures;

namespace Rewound.Tests;

public class LibraryReaderTests
{
    static readonly DateTimeOffset Added = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    static FakePhoneDb SamplePhone(string linkTable = "container_item", bool store = true)
    {
        var db = new FakePhoneDb { LinkTable = linkTable, WithStoreTable = store };
        db.Songs.Add(new(-9_000_000_000_000_000_000, "Track One", "Ella Langley", "Hits", "Country", 12,
            DateAdded: FakePhoneDb.Apple(Added), SyncId: unchecked((long)0xC9C32A6124F8EEA9), Skips: 2, Rating: 80));
        db.Songs.Add(new(42, "Track Two (feat. Lil Yachty)", "Ella Langley", "Hits", "Country", 0));
        db.Songs.Add(new(43, "Podcast Ep", "PodGuy", "Show", "Podcast", 999, MediaType: 2));
        db.Songs.Add(new(44, "Cloud Only", "Someone", "Album", "Pop", 3, Location: ""));
        db.Playlists.Add(new(10, "Shanties", [42, -9_000_000_000_000_000_000]));
        db.Playlists.Add(new(11, "Music", [42], DistinguishedKind: 4));
        db.Playlists.Add(new(12, "Hidden", [42], Hidden: true));
        db.Playlists.Add(new(13, "A Folder", [42], Folder: true));
        db.Playlists.Add(new(14, "Smart One", [42], Smart: true));
        db.Playlists.Add(new(15, "Only Podcasts", [43]));
        return db;
    }

    [Theory]
    [InlineData("container_item")]
    [InlineData("container_items")]
    public void Reads_songs_and_user_playlists_from_either_schema(string linkTable)
    {
        using var tmp = new TempFolder();
        var read = PhoneLibraryReader.Read(SamplePhone(linkTable).WriteTo(tmp.Sub("pull")), DateTimeOffset.Now);

        Assert.Equal(3, read.Tracks.Count);                            // media_type 8 only: the podcast is left out
        var one = read.Tracks.Single(t => t.Title == "Track One");
        Assert.Equal("831993AF1D7C0000", one.PhonePid);                // negative 64-bit pid, masked
        Assert.Equal("C9C32A6124F8EEA9", one.ITunesPid);              // item_store.sync_id
        Assert.Equal(12, one.Plays);
        Assert.Equal(2, one.Skips);
        Assert.Equal(80, one.Rating);
        Assert.Equal(Added, one.DateAdded);
        Assert.False(read.Tracks.Single(t => t.Title == "Cloud Only").HasLocalFile);

        var pl = Assert.Single(read.Playlists);                        // system, hidden, folder, smart and empty lists skipped
        Assert.Equal("Shanties", pl.Name);
        Assert.Equal(["000000000000002A", "831993AF1D7C0000"], pl.TrackIds);   // in position order
    }

    [Fact]
    public void Songs_that_arent_in_the_library_are_left_out_unless_they_were_played()
    {
        using var tmp = new TempFolder();
        var db = new FakePhoneDb();
        db.Songs.Add(new(1, "Mine", "Band", "Album", "Rock", 0));
        db.Songs.Add(new(2, "Only Rated Once", "Stranger", "Single", "Pop", 0, Location: "", InLibrary: false));
        db.Songs.Add(new(3, "Streamed", "Other", "Single", "Pop", 4, Location: "", InLibrary: false));
        var read = PhoneLibraryReader.Read(db.WriteTo(tmp.Path), DateTimeOffset.Now);
        Assert.Equal(["Mine", "Streamed"], read.Tracks.Select(t => t.Title).Order());
    }

    [Fact]
    public void Reads_the_wal_file()
    {
        using var tmp = new TempFolder();
        var folder = SamplePhone().WriteTo(tmp.Sub("pull"));
        Assert.True(new FileInfo(Path.Combine(folder, "MediaLibrary.sqlitedb-wal")).Length > 0, "fixture should leave data in the WAL");
        Assert.NotEmpty(PhoneLibraryReader.Read(folder, DateTimeOffset.Now).Tracks);
        // The pull itself is left exactly as it was.
        Assert.True(new FileInfo(Path.Combine(folder, "MediaLibrary.sqlitedb-wal")).Length > 0);
    }

    [Fact]
    public void Works_without_the_store_table()
    {
        using var tmp = new TempFolder();
        var read = PhoneLibraryReader.Read(SamplePhone(store: false).WriteTo(tmp.Sub("pull")), DateTimeOffset.Now);
        Assert.All(read.Tracks, t => Assert.Null(t.ITunesPid));
    }

    [Fact]
    public void Reads_the_itunes_xml_music_only()
    {
        using var tmp = new TempFolder();
        var xml = new FakeITunesXml();
        xml.Songs.Add(new("2F5BB354D0F9961B", "Song A", "Artist", "Album", "Rock", 7, Added: Added, LastPlayed: Added.AddDays(3)));
        xml.Songs.Add(new("7605A1096670D83F", "Cloud Song", "Artist", "Album", "Rock", 2, Location: null));
        xml.Songs.Add(new("1111111111111111", "Some Podcast Ep", "PodGuy", "Show", "Podcast", 99, Extra: "<key>Podcast</key><true/>"));
        xml.Songs.Add(new("2222222222222222", "A Movie", "", "", "", 99, Extra: "<key>Movie</key><true/><key>Has Video</key><true/>"));
        xml.Playlists.Add(("Road Trip", ["2F5BB354D0F9961B", "1111111111111111"], null));
        xml.Playlists.Add(("Recently Added", ["2F5BB354D0F9961B"], "<key>Smart Info</key><data>AA==</data>"));
        xml.Playlists.Add(("Music", ["2F5BB354D0F9961B"], "<key>Distinguished Kind</key><integer>4</integer>"));

        var read = ITunesXmlReader.Read(xml.WriteTo(tmp.Sub("lib.xml")));
        Assert.Equal(2, read.Tracks.Count);
        var a = read.Tracks.Single(t => t.Title == "Song A");
        Assert.Equal(7, a.Plays);
        Assert.Equal(Added.AddDays(3), a.LastPlayed);
        Assert.True(a.HasLocalFile);
        Assert.False(read.Tracks.Single(t => t.Title == "Cloud Song").HasLocalFile);
        var pl = Assert.Single(read.Playlists);
        Assert.Equal(["2F5BB354D0F9961B"], pl.TrackIds);              // the podcast is dropped from the playlist
    }
}
