using System.Text;
using Rewound.Core.Migration;
using Rewound.Core.Storage;
using Rewound.Core.Text;
using Rewound.Device;
using Rewound.Tests.Fixtures;

namespace Rewound.Tests;

public class TrackKeyTests
{
    [Theory]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("  AC/DC  ", "ac dc")]
    [InlineData("Song (feat. Someone)", "song")]
    [InlineData("Song [ft. Someone]", "song")]
    [InlineData("Song feat. Someone Else", "song")]
    [InlineData("Don't Stop—Believin'!", "don t stop believin")]
    [InlineData("紅蓮華", "紅蓮華")]
    public void Normalizes(string input, string expected) => Assert.Equal(expected, TrackKey.Normalize(input));

    [Fact]
    public void Repairs_artist_and_title_packed_into_a_file_name()
    {
        Assert.Equal(TrackKey.Loose("Some Artist", "Some Song"), TrackKey.Loose("", " - Some Artist - Some Song.MP3"));
    }
}

public class PlistTests
{
    [Fact]
    public void Round_trips_xml()
    {
        var value = new Dictionary<string, object>
        {
            ["s"] = "text & <stuff>", ["n"] = 42L, ["b"] = true, ["d"] = new byte[] { 1, 2, 3 },
            ["a"] = new List<object> { "x", 1L }, ["big"] = -5L,
        };
        var back = Plist.ParseDict(Plist.ToXml(value));
        Assert.Equal("text & <stuff>", back["s"]);
        Assert.Equal(42L, back["n"]);
        Assert.Equal(true, back["b"]);
        Assert.Equal(new byte[] { 1, 2, 3 }, back["d"]);
        Assert.Equal(new List<object> { "x", 1L }, back["a"]);
        Assert.Equal(-5L, back["big"]);
    }

    [Fact]
    public void Reads_binary()
    {
        // { "a": 1 } as a binary plist: dict, key, value; offset table; trailer.
        var objects = new byte[] { 0xD1, 0x01, 0x02, 0x51, (byte)'a', 0x10, 0x01 };
        var bytes = new List<byte>(Encoding.ASCII.GetBytes("bplist00"));
        bytes.AddRange(objects);
        int table = bytes.Count;
        bytes.AddRange(new byte[] { 8, 11, 13 });
        var trailer = new byte[32];
        trailer[6] = 1; trailer[7] = 1; trailer[15] = 3; trailer[31] = (byte)table;
        bytes.AddRange(trailer);
        Assert.Equal(1L, Plist.ParseDict(bytes.ToArray())["a"]);
    }
}

public class MigrationTests
{
    const string SnapshotJson = """
        {"TakenLocal":"2026-12-05T22:52:18.1450859-08:00","Source":"C:\\Users\\Alex\\Documents\\MyWrapped\\phone\\iPhone Library.xml","Tracks":[
          {"Id":"00000000000D449D","Name":"Song One","Artist":"Band","AlbumArtist":"Band","Album":"LP","Genre":"Rock","Plays":140,
           "DurationMs":215385,"LastPlayed":"2026-11-28T12:23:07-08:00","DateAdded":"2026-06-19T09:11:47-07:00"},
          {"Id":"k:other|x|y","Name":"Song Two","Artist":"Other","AlbumArtist":"","Album":"","Genre":"","Plays":3,"DurationMs":1000,
           "LastPlayed":null,"DateAdded":null}]}
        """;

    [Fact]
    public void Imports_snapshot_files_once_and_leaves_the_source_alone()
    {
        using var tmp = new TempFolder();
        var from = Directory.CreateDirectory(tmp.Sub("MyWrapped"));
        var snapDir = from.CreateSubdirectory("snapshots");
        var file = Path.Combine(snapDir.FullName, "snapshot-2026-12-05.json");
        File.WriteAllText(file, SnapshotJson);
        var stamp = File.GetLastWriteTimeUtc(file);

        using var store = RewoundStore.Open(tmp.Sub("data"));
        var importer = new PrototypeImporter(store);
        var plan = importer.Plan(from.FullName);
        var item = Assert.Single(plan.Items);
        Assert.False(item.AlreadyImported);
        importer.Import(plan);

        var snap = Assert.Single(store.Snapshots());
        Assert.Equal(SnapshotKinds.Migration, snap.Kind);
        Assert.Equal(SnapshotSources.Import, snap.Source);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 6, 52, 18, TimeSpan.Zero), snap.TakenAt);
        var obs = store.Observations(snap.Id);
        Assert.Equal(140, obs.Single(o => store.Tracks().Single(t => t.Id == o.TrackId).Title == "Song One").PhonePlays);
        Assert.Equal("00000000000D449D", store.Tracks().Single(t => t.Title == "Song One").PhonePid);

        Assert.True(importer.Plan(from.FullName).Items.Single().AlreadyImported);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public void Prefers_the_raw_phone_pull_over_the_snapshot_file()
    {
        using var tmp = new TempFolder();
        var from = Directory.CreateDirectory(tmp.Sub("MyWrapped"));
        File.WriteAllText(Path.Combine(from.CreateSubdirectory("snapshots").FullName, "snapshot-2026-12-05.json"), SnapshotJson);
        var phone = new FakePhoneDb();
        phone.Songs.Add(new(869533, "Song One", "Band", "LP", "Rock", 140, SyncId: 77));
        phone.WriteTo(Path.Combine(from.FullName, "phone", "pulls", "2026-12-05"));

        using var store = RewoundStore.Open(tmp.Sub("data"));
        var importer = new PrototypeImporter(store);
        importer.Import(importer.Plan(from.FullName));
        var snap = Assert.Single(store.Snapshots());
        Assert.Equal(SnapshotSources.Phone, snap.Source);
        Assert.Equal("000000000000004D", Assert.Single(store.Tracks()).ITunesPid);
        Assert.Single(Directory.GetDirectories(Path.Combine(tmp.Sub("data"), "pulls")));
    }
}
