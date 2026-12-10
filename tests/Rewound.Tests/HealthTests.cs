using Rewound.Core.Health;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Tests.Fixtures;

namespace Rewound.Tests;

public class HealthTests
{
    // MPEG-1 Layer III, 128 kbps, 44.1 kHz: 417 bytes a frame.
    static readonly byte[] Mpeg1Header = [0xFF, 0xFB, 0x90, 0x00];
    // MPEG-2 Layer III, 64 kbps, 16 kHz: what the junk in a real damaged file parsed as (NOTES §5).
    static readonly byte[] Mpeg2Header = [0xFF, 0xF3, 0x88, 0x00];

    static byte[] Id3(int size, byte flags = 0, int padding = 0)
    {
        var tag = new byte[10 + size + ((flags & 0x10) != 0 ? 10 : 0)];
        "ID3"u8.CopyTo(tag);
        tag[3] = 3; tag[5] = flags;
        tag[6] = (byte)((size >> 21) & 0x7F); tag[7] = (byte)((size >> 14) & 0x7F);
        tag[8] = (byte)((size >> 7) & 0x7F); tag[9] = (byte)(size & 0x7F);
        for (int i = 10; i < 10 + size - padding; i++) tag[i] = (byte)'T';   // frames; the last `padding` bytes stay zero
        return tag;
    }

    static byte[] Frames(int count, byte[] header, int length)
    {
        var b = new byte[count * length];
        for (int f = 0; f < count; f++)
        {
            header.CopyTo(b, f * length);
            b.AsSpan(f * length + 4, length - 4).Fill(0x55);
        }
        return b;
    }

    static byte[] Stream(int count = 20) => Frames(count, Mpeg1Header, 417);

    static byte[] Junk(byte[] header, int size)
    {
        var b = new byte[size];
        b.AsSpan().Fill(0x11);
        header.CopyTo(b, 0);
        return b;
    }

    static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void A_clean_file_has_no_junk()
    {
        var m = Mp3Inspector.Inspect(Concat(Id3(1000, padding: 200), Stream()));
        Assert.Equal(1010, m.TagEnd);
        Assert.Equal(1010, m.DataStart);
        Assert.Equal(1010, m.StreamStart);
        Assert.Equal(0, m.JunkBytes);
        Assert.False(m.IsDamaged);
        Assert.Equal("MPEG-1 Layer III, 44.1 kHz", m.StreamFormat!.ToString());
    }

    [Fact]
    public void Zero_padding_after_the_tag_is_not_junk()
    {
        var m = Mp3Inspector.Inspect(Concat(Id3(100), new byte[300], Stream()));
        Assert.Equal(110, m.TagEnd);
        Assert.Equal(410, m.DataStart);
        Assert.Equal(0, m.JunkBytes);
    }

    [Fact]
    public void Junk_that_reads_as_another_format_is_damage()
    {
        var m = Mp3Inspector.Inspect(Concat(Id3(500), Junk(Mpeg2Header, 28_705), Stream()));
        Assert.Equal(28_705, m.JunkBytes);
        Assert.True(m.IsDamaged);
        Assert.Equal("MPEG-2 Layer III, 16 kHz", m.JunkFormat!.ToString());
    }

    [Fact]
    public void A_broken_frame_of_the_same_format_and_a_second_tag_are_not_damage()
    {
        var sameFormat = Mp3Inspector.Inspect(Concat(Id3(100), Junk(Mpeg1Header, 120), Stream()));
        Assert.Equal(120, sameFormat.JunkBytes);
        Assert.False(sameFormat.IsDamaged);

        var secondTag = Mp3Inspector.Inspect(Concat(Id3(100), Id3(200), Stream()));
        Assert.Equal(210, secondTag.JunkBytes);
        Assert.Null(secondTag.JunkFormat);
        Assert.False(secondTag.IsDamaged);
    }

    [Fact]
    public void Tag_footer_and_files_without_a_tag()
    {
        Assert.Equal(130, Mp3Inspector.TagEnd(Id3(110, flags: 0x10)));
        var noTag = Mp3Inspector.Inspect(Stream());
        Assert.Equal(0, noTag.TagEnd);
        Assert.Equal(0, noTag.StreamStart);
        var noAudio = Mp3Inspector.Inspect(Concat(Id3(10), Junk(Mpeg2Header, 2000)));
        Assert.Null(noAudio.StreamStart);
        Assert.False(noAudio.IsDamaged);
    }

    [Fact]
    public void Reading_a_file_matches_reading_its_bytes_even_with_a_big_tag()
    {
        using var tmp = new TempFolder();
        var bytes = Concat(Id3(Mp3Inspector.Window + 1000), Junk(Mpeg2Header, 5000), Stream());
        File.WriteAllBytes(tmp.Sub("a.mp3"), bytes);
        var fromFile = Mp3Inspector.Inspect(tmp.Sub("a.mp3"));
        Assert.Equal(Mp3Inspector.Inspect(bytes), fromFile);
        Assert.Equal(5000, fromFile.JunkBytes);
        Assert.True(fromFile.IsDamaged);
    }

    [Theory]
    [InlineData("file://localhost/D:/Music/a%20b.mp3", @"D:\Music\a b.mp3")]
    [InlineData("file:///C:/Music/x.m4a", @"C:\Music\x.m4a")]
    [InlineData("file://server/share/x.mp3", @"\\server\share\x.mp3")]
    [InlineData("http://example.com/x.mp3", null)]
    public void Location_urls_become_windows_paths(string url, string? path) =>
        Assert.Equal(path, ITunesXmlReader.FilePath(url));

    static string Url(string path) => new Uri(path).AbsoluteUri;

    [Fact]
    public void Scan_finds_each_kind_of_problem_and_nothing_else()
    {
        using var tmp = new TempFolder();
        File.WriteAllBytes(tmp.Sub("clean.mp3"), Concat(Id3(100), Stream()));
        File.WriteAllBytes(tmp.Sub("damaged.mp3"), Concat(Id3(100), Junk(Mpeg2Header, 3000), Stream()));
        File.WriteAllBytes(tmp.Sub("song.m4a"), [1, 2, 3]);

        var xml = new FakeITunesXml();
        xml.Songs.Add(new("0000000000000001", "Clean", "Band", "LP", "Rock", 5, Location: Url(tmp.Sub("clean.mp3"))));
        xml.Songs.Add(new("0000000000000002", "Damaged", "Band", "LP", "Rock", 9, Location: Url(tmp.Sub("damaged.mp3"))));
        xml.Songs.Add(new("0000000000000003", "Gone", "Band", "LP", "Rock", 1, Location: Url(tmp.Sub("gone.mp3"))));
        xml.Songs.Add(new("0000000000000004", "In The Cloud", "Band", "LP", "Rock", 0, Location: null,
            Extra: "<key>Track Type</key><string>Remote</string>"));
        xml.Songs.Add(new("0000000000000005", "AAC", "Band", "LP", "Rock", 2, Location: Url(tmp.Sub("song.m4a"))));
        xml.Songs.Add(new("0000000000000006", "Somebody - Song.MP3", "", "", "", 4, Location: Url(tmp.Sub("song.m4a"))));
        xml.Songs.Add(new("0000000000000007", "Upload", "www.youtube.com", "", "Pop", 1, Location: Url(tmp.Sub("song.m4a"))));
        var itunes = ITunesXmlReader.Read(xml.WriteTo(tmp.Sub("lib.xml")));

        var phoneDb = new FakePhoneDb();
        phoneDb.Songs.Add(new(1, "Damaged", "Band", "LP", "Rock", 30, SyncId: 2));
        phoneDb.Songs.Add(new(2, "Delisted", "Someone", "Single", "Pop", 7, Location: ""));
        phoneDb.Songs.Add(new(3, "AAC", "Band", "LP", "Rock", 2, Location: ""));
        var phone = PhoneLibraryReader.Read(phoneDb.WriteTo(tmp.Sub("pull")), DateTimeOffset.Now);

        var report = HealthScanner.Scan(itunes, phone, "test");

        var damaged = Assert.Single(report.Of(HealthIssueKind.DamagedMp3));
        Assert.Equal("Damaged", damaged.Title);
        Assert.Equal(3000, damaged.JunkBytes);
        Assert.Equal(30, damaged.Plays);                          // the phone's higher count
        Assert.Equal(tmp.Sub("damaged.mp3"), damaged.Path);
        Assert.Equal("Gone", Assert.Single(report.Of(HealthIssueKind.MissingFile)).Title);
        Assert.Equal("In The Cloud", Assert.Single(report.Of(HealthIssueKind.CloudOnly)).Title);

        var cantPlay = report.Of(HealthIssueKind.PhoneCantPlay).ToDictionary(i => i.Title);
        Assert.Equal(2, cantPlay.Count);
        Assert.Contains("iTunes doesn't have it", cantPlay["Delisted"].Detail);
        Assert.Contains("next sync should put it back", cantPlay["AAC"].Detail);

        var details = report.Of(HealthIssueKind.MissingDetails).ToDictionary(i => i.Title);
        Assert.Equal(2, details.Count);
        Assert.Equal("No artist, no genre, the title looks like a file name.", details["Somebody - Song.MP3"].Detail);
        Assert.Equal("The artist is a web address.", details["Upload"].Detail);

        Assert.Equal(2, report.Mp3sChecked);
        Assert.Equal(7, report.ITunesSongs);
        Assert.Equal(3, report.PhoneSongs);
    }

    [Fact]
    public void Report_saves_and_loads()
    {
        using var tmp = new TempFolder();
        Assert.Null(HealthReport.Load(tmp.Path));
        var report = new HealthReport
        {
            ScannedAt = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.FromHours(-5)),
            ITunesSongs = 3,
            Issues = [new HealthIssue { Kind = HealthIssueKind.DamagedMp3, Title = "X", JunkBytes = 12, Path = @"D:\x.mp3" }],
        };
        report.Save(tmp.Path);
        Assert.Contains("\"DamagedMp3\"", File.ReadAllText(tmp.Sub(HealthReport.FileName)));
        var back = HealthReport.Load(tmp.Path)!;
        Assert.Equal(report.ScannedAt, back.ScannedAt);
        Assert.Equal(report.Issues[0], back.Issues[0]);

        File.WriteAllText(tmp.Sub(HealthReport.FileName), "{ not json");
        Assert.Null(HealthReport.Load(tmp.Path));
    }

    [Fact]
    public void Latest_pull_is_the_newest_folder_with_a_database()
    {
        using var tmp = new TempFolder();
        Assert.Null(PhonePuller.Latest(tmp.Path));
        Directory.CreateDirectory(tmp.Sub(@"pulls\2026-12-01_093000"));
        File.WriteAllText(tmp.Sub(@"pulls\2026-12-01_093000\MediaLibrary.sqlitedb"), "");
        Directory.CreateDirectory(tmp.Sub(@"pulls\2026-12-02_100000"));   // a pull that failed part way
        var latest = PhonePuller.Latest(tmp.Path)!.Value;
        Assert.EndsWith("2026-12-01_093000", latest.Folder);
        Assert.Equal(new DateTime(2026, 12, 1, 9, 30, 0), latest.PulledAt.LocalDateTime);
    }
}
