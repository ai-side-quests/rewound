using System.IO.Compression;
using System.Text.Json;
using Rewound.Core.Friends;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

public class FriendsTests
{
    static DateTimeOffset D(int y, int m, int d) => new(y, m, d, 12, 0, 0, TimeSpan.Zero);

    static ShareFile Person(string name, params (string Artist, string Title, int Plays)[] songs) => new()
    {
        Name = name,
        Year = 2026,
        Totals = new ShareTotals(songs.Sum(s => s.Plays) * 3.5, songs.Sum(s => s.Plays), songs.Length, songs.Select(s => s.Artist).Distinct().Count()),
        TopSongs = [.. songs.OrderByDescending(s => s.Plays).Select(s => new ShareSong(s.Title, s.Artist, s.Plays, s.Plays * 3.5))],
        TopArtists = [.. songs.GroupBy(s => s.Artist).Select(g => new ShareArtist(g.Key, g.Sum(s => s.Plays), g.Sum(s => s.Plays) * 3.5))
            .OrderByDescending(a => a.Plays)],
    };

    // ------------------------------------------------------------------ share files

    [Fact]
    public void A_rewind_becomes_a_share_file_that_reads_back()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        var dev = store.AddDevice("U", "Phone", D(2025, 12, 1));
        var svc = new SnapshotService(store);
        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, D(2025, 12, 30), Phone("A", "Alpha", "Band A", 0, added: D(2020, 1, 1)),
            Phone("B", "Beta", "Band B", 0, added: D(2020, 1, 1))), null, dev, SnapshotKinds.Manual));
        svc.Take(new SnapshotRequest(Read(LibrarySource.Phone, D(2026, 12, 30), Phone("A", "Alpha", "Band A", 30, added: D(2020, 1, 1)),
            Phone("B", "Beta", "Band B", 12, added: D(2020, 1, 1))), null, dev, SnapshotKinds.Manual));
        var report = new WrappedBuilder(store).Build(new WrappedOptions { Year = 2026, TimeZone = TimeZoneInfo.Utc, Now = D(2027, 1, 2) });

        var file = ShareFile.FromReport(report, "Sam", "1.0");
        Assert.Equal("Sam 2026.rewound", file.FileName());
        string path = Path.Combine(tmp.Path, file.FileName());
        file.Write(path);
        var back = ShareFile.Read(path);

        Assert.Equal("Sam", back.Name);
        Assert.Equal(2026, back.Year);
        Assert.Equal(42, back.Totals.Plays);
        Assert.Equal(["Alpha", "Beta"], back.TopSongs.Select(s => s.Title));
        Assert.Equal("Band A", back.TopSongs[0].Artist);
        Assert.Equal(12, back.MonthlyMinutes.Count);
        string json = File.ReadAllText(path);
        Assert.DoesNotContain("trackId", json);
        Assert.DoesNotContain("\"key\"", json);
    }

    [Fact]
    public void Refuses_what_isnt_a_share_file_and_trims_the_rest()
    {
        Assert.Throws<InvalidDataException>(() => ShareFile.Parse("{\"hello\": 1}"));
        Assert.Throws<InvalidDataException>(() => ShareFile.Parse("not json"));
        Assert.Throws<InvalidDataException>(() => ShareFile.Parse("""{"format":"rewound-share","schema":99,"name":"A","year":2026}"""));
        Assert.Throws<InvalidDataException>(() => ShareFile.Parse("""{"format":"rewound-share","schema":1,"name":"  ","year":2026}"""));

        var songs = string.Join(",", Enumerable.Range(1, 80).Select(i => $$"""{"title":"Song {{i}}","artist":"X","plays":-{{i}},"minutes":1}"""));
        var f = ShareFile.Parse($$"""
            {"format":"rewound-share","schema":1,"name":"{{new string('n', 90)}}","year":2026,"source":"weird",
             "totals":{"minutes":-5,"plays":3,"songs":1,"artists":1},"topSongs":[{{songs}}],"monthlyMinutes":[1,2]}
            """);
        Assert.Equal(40, f.Name.Length);
        Assert.Equal(ShareSources.Rewound, f.Source);
        Assert.Equal(50, f.TopSongs.Count);
        Assert.All(f.TopSongs, s => Assert.Equal(0, s.Plays));
        Assert.Equal(0, f.Totals.Minutes);
        Assert.Equal(12, f.MonthlyMinutes.Count);
    }

    // ------------------------------------------------------------------ Spotify

    static string Account(params (string End, string Artist, string Track, long Ms)[] rows) =>
        JsonSerializer.Serialize(rows.Select(r => new { endTime = r.End, artistName = r.Artist, trackName = r.Track, msPlayed = r.Ms }));

    [Fact]
    public void Reads_spotify_account_data_counting_plays_of_30_seconds()
    {
        using var tmp = new TempFolder();
        string dir = tmp.Sub("spotify");
        Directory.CreateDirectory(Path.Combine(dir, "Spotify Account Data"));
        File.WriteAllText(Path.Combine(dir, "Spotify Account Data", "StreamingHistory_music_0.json"), Account(
            ("2026-01-05 10:00", "Band A", "Alpha", 200_000),
            ("2026-01-05 10:04", "Band A", "Alpha", 180_000),
            ("2026-02-01 09:00", "Band B", "Beta", 29_999),      // too short to count, but its minutes do
            ("2026-03-01 09:00", "Band B", "Beta", 60_000),
            ("2025-12-31 09:00", "Band C", "Old", 200_000)));    // another year
        File.WriteAllText(Path.Combine(dir, "Spotify Account Data", "StreamingHistory_podcast_0.json"), "[]");

        Assert.True(SpotifyImport.Looks(dir));
        var r = SpotifyImport.Read(dir, "Riley", 2026, TimeZoneInfo.Utc);
        var f = r.File;
        Assert.Equal(ShareSources.Spotify, f.Source);
        Assert.Equal(3, f.Totals.Plays);
        Assert.Equal(2, f.Totals.Songs);
        Assert.Equal(Math.Round(469_999 / 60000.0, 1), f.Totals.Minutes);
        Assert.Equal(("Alpha", 2), (f.TopSongs[0].Title, f.TopSongs[0].Plays));
        Assert.Equal("Band A", f.TopArtists[0].Name);
        Assert.Equal([2025, 2026], r.Years);
        Assert.Throws<InvalidDataException>(() => SpotifyImport.Read(dir, "Riley", 2024, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Prefers_extended_history_from_a_zip_and_skips_podcasts()
    {
        using var tmp = new TempFolder();
        string zip = tmp.Sub("my_spotify_data.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            void Add(string name, string text) { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
            Add("Spotify Account Data/StreamingHistory_music_0.json", Account(("2026-01-05 10:00", "Wrong", "Wrong", 200_000)));
            Add("Spotify Extended Streaming History/Streaming_History_Audio_2026.json", JsonSerializer.Serialize(new object[]
            {
                new { ts = "2026-04-01T10:00:00Z", ms_played = 200_000, master_metadata_track_name = "Gamma", master_metadata_album_artist_name = "Band G", master_metadata_album_album_name = "G Album" },
                new { ts = "2026-04-02T10:00:00Z", ms_played = 200_000, master_metadata_track_name = "Gamma", master_metadata_album_artist_name = "Band G", master_metadata_album_album_name = "G Album" },
                new { ts = "2026-04-03T10:00:00Z", ms_played = 900_000, master_metadata_track_name = (string?)null, master_metadata_album_artist_name = (string?)null, master_metadata_album_album_name = (string?)null },
            }));
            Add("Spotify Account Data/Wrapped2026.json", """{"topGenres": {"topGenres": ["metalcore", "pop punk"]}}""");
        }

        var r = SpotifyImport.Read(zip, "Riley", null, TimeZoneInfo.Utc);
        Assert.Equal("extended streaming history", r.Kind);
        Assert.Equal(2026, r.File.Year);
        Assert.Equal(2, r.File.Totals.Plays);
        Assert.Equal("Gamma", Assert.Single(r.File.TopSongs).Title);
        Assert.Equal("G Album", Assert.Single(r.File.TopAlbums).Title);
        Assert.Equal(["metalcore", "pop punk"], r.File.TopGenres.Select(g => g.Name));
        Assert.Equal(Math.Round(400_000 / 60000.0, 1), r.File.Totals.Minutes);
    }

    [Fact]
    public void Says_so_when_a_folder_has_no_listening_history()
    {
        using var tmp = new TempFolder();
        File.WriteAllText(tmp.Sub("Userdata.json"), "{}");
        Assert.False(SpotifyImport.Looks(tmp.Path));
        Assert.Throws<InvalidDataException>(() => SpotifyImport.Read(tmp.Path, "X", null));
    }

    // ------------------------------------------------------------------ comparing

    [Fact]
    public void Match_is_100_for_the_same_taste_and_0_for_none_in_common()
    {
        var a = Person("A", ("Band A", "Alpha", 10), ("Band B", "Beta", 5));
        var same = Person("B", ("Band A", "Alpha", 20), ("Band B", "Beta", 10));
        var other = Person("C", ("Band X", "Xray", 10));
        Assert.Equal(100, Comparison.MatchPercent(a, same));
        Assert.Equal(0, Comparison.MatchPercent(a, other));
    }

    [Fact]
    public void Collaborations_and_remasters_match_spotifys_names()
    {
        var mine = Person("Me", ("ILLENIUM & All Time Low", "Back To You", 10), ("Queen", "Bohemian Rhapsody", 4));
        var theirs = Person("Them", ("ILLENIUM", "Back To You", 8), ("Queen", "Bohemian Rhapsody - Remastered 2011", 3));
        var pair = Comparison.Pair(mine, theirs);
        Assert.Equal(100, pair.MatchPercent);
        Assert.Equal(2, pair.SharedArtists.Count);
        Assert.Equal(2, pair.SharedSongs.Count);
        Assert.Equal("Me", pair.MoreListening);
    }

    [Fact]
    public void A_group_has_an_anthem_a_best_match_and_a_most_unique()
    {
        var people = new[]
        {
            Person("Ana", ("Band A", "Alpha", 10), ("Band B", "Beta", 5)),
            Person("Ben", ("Band A", "Alpha", 8), ("Band B", "Beta", 6)),
            Person("Cy", ("Band A", "Alpha", 2), ("Band Z", "Zed", 20)),
            Person("Ana", ("Band Q", "Quiet", 3)),
        };
        var g = Comparison.Group(people);

        Assert.Equal("Band A", g.ArtistAnthem!.Title);
        Assert.Equal(["Ana", "Ben", "Cy"], g.ArtistAnthem.People);
        Assert.Equal("Alpha", g.SongAnthem!.Title);
        Assert.Equal(("Ana", "Ben"), (g.BestMatch!.A, g.BestMatch.B));
        Assert.Equal(6, g.Matches.Count);
        Assert.Equal("Ana (2)", g.MostUnique!.Name);
        Assert.Equal(["Band A", "Band B"], g.SharedFavorites.Select(a => a.Title));
        Assert.Equal("Cy", g.ByMinutes[0].Name);
        Assert.Equal(4, g.Tops.Count);
        Assert.Throws<ArgumentException>(() => Comparison.Group([people[0]]));
    }

    // ------------------------------------------------------------------ storing friends

    [Fact]
    public void Stores_one_year_per_friend_and_replaces_it()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Path);
        long id = store.SaveFriend("Riley", 2026, ShareSources.Spotify, "{}");
        Assert.Equal(id, store.SaveFriend("riley", 2026, ShareSources.Rewound, "{\"v\":2}"));
        store.SaveFriend("Riley", 2025, ShareSources.Rewound, "{}");

        var f = Assert.Single(store.Friends(2026));
        Assert.Equal(ShareSources.Rewound, f.Source);
        Assert.Equal("{\"v\":2}", f.ShareJson);
        Assert.Equal(2, store.Friends().Count);
        Assert.True(store.RemoveFriend(id));
        Assert.Empty(store.Friends(2026));
    }
}
