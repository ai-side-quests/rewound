using System.IO.Compression;
using System.Text.Json;
using Rewound.Core.Friends;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Streaming;
using Rewound.Core.Wrapped;
using Rewound.Tests.Fixtures;
using static Rewound.Tests.SnapshotServiceTests;

namespace Rewound.Tests;

/// <summary>The user's own Spotify history, counted with the library's plays (SPEC §6).</summary>
public class StreamingTests
{
    static DateTimeOffset D(int y, int m, int d, int h = 12, int min = 0, int s = 0) => new(y, m, d, h, min, s, TimeSpan.Zero);
    static readonly DateTimeOffset LongAgo = D(2020, 1, 1);

    /// <summary>A profile whose library has 30 plays of Alpha (Band A, Rock) in 2026, 10 of Beta and none of Quiet.</summary>
    sealed class Bench : IDisposable
    {
        readonly TempFolder _tmp = new();
        int _files;
        public RewoundStore Store { get; }

        public Bench(bool firstYear = false)
        {
            Store = RewoundStore.Open(_tmp.Sub("data"));
            var dev = Store.AddDevice("U", "Phone", D(2025, 12, 1));
            if (!firstYear) Snap(dev, D(2025, 12, 31), alpha: 100, beta: 5);
            Snap(dev, D(2026, 12, 31), alpha: 130, beta: 15);
        }

        void Snap(DeviceRow dev, DateTimeOffset at, int alpha, int beta) =>
            new SnapshotService(Store).Take(new SnapshotRequest(Read(LibrarySource.Phone, at,
            [
                Phone("A", "Alpha", "Band A", alpha, added: LongAgo) with { Genre = "Rock", Album = "First" },
                Phone("B", "Beta", "Band B", beta, added: LongAgo) with { Genre = "Pop" },
                Phone("Q", "Quiet", "Band A", 0, added: LongAgo) with { Genre = "Rock" },
            ]), null, dev, SnapshotKinds.Manual));

        public string Extended(params (DateTimeOffset At, string Artist, string Track, long Ms)[] rows) => Zip("Streaming_History_Audio_2026_0.json",
            JsonSerializer.Serialize(rows.Select(r => new
            {
                ts = r.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), ms_played = r.Ms, master_metadata_track_name = r.Track,
                master_metadata_album_artist_name = r.Artist, master_metadata_album_album_name = r.Track + " Album",
            })));

        /// <summary>Account data: times to the minute, no albums.</summary>
        public string Account(params (DateTimeOffset At, string Artist, string Track, long Ms)[] rows) => Zip("StreamingHistory_music_0.json",
            JsonSerializer.Serialize(rows.Select(r => new
            {
                endTime = r.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm"), artistName = r.Artist, trackName = r.Track, msPlayed = r.Ms,
            })));

        public string Zip(string name, string text)
        {
            string path = _tmp.Sub($"spotify{++_files}.zip");
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            using var w = new StreamWriter(z.CreateEntry("Spotify/" + name).Open());
            w.Write(text);
            return path;
        }

        public WrappedReport Year(int year = 2026, bool streaming = true) =>
            new WrappedBuilder(Store).Build(new WrappedOptions { Year = year, TimeZone = TimeZoneInfo.Utc, Now = D(2027, 1, 2), IncludeStreaming = streaming });

        public AllTimeReport AllTime() => new AllTimeBuilder(Store).Build(new AllTimeOptions { TimeZone = TimeZoneInfo.Utc, Now = D(2027, 1, 2) });

        public int Plays => Store.StreamedServices().Sum(s => s.Plays);

        public void Dispose() { Store.Dispose(); _tmp.Dispose(); }
    }

    // ------------------------------------------------------------------ adding downloads

    [Fact]
    public void Adding_the_same_download_twice_counts_it_once()
    {
        using var b = new Bench();
        string zip = b.Extended((D(2026, 3, 1), "Band S", "Streamed", 200_000), (D(2026, 3, 2), "Band S", "Streamed", 200_000), (D(2026, 3, 3), "Band S", "Short", 10_000));
        var first = StreamingHistory.AddSpotify(b.Store, zip);
        Assert.Equal((3, 2, true), (first.Added, first.Plays, first.Detailed));
        Assert.Equal((D(2026, 3, 1), D(2026, 3, 3)), (first.From, first.To));
        StreamingHistory.AddSpotify(b.Store, zip);
        Assert.Equal(2, b.Plays);
    }

    [Fact]
    public void A_newer_download_adds_what_came_after()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 3, 1), "S", "One", 200_000), (D(2026, 3, 2), "S", "Two", 200_000)));
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 3, 1), "S", "One", 200_000), (D(2026, 3, 2), "S", "Two", 200_000), (D(2026, 12, 30), "S", "Three", 200_000)));
        Assert.Equal(3, b.Plays);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Extended_history_and_account_data_never_count_the_same_stream_twice(bool extendedFirst)
    {
        using var b = new Bench();
        // The account data has the last two streams of the extended history (to the minute) and one after it.
        string extended = b.Extended((D(2024, 5, 1), "S", "Old", 200_000), (D(2026, 3, 1, 10, 5, 42), "S", "One", 200_000), (D(2026, 3, 2, 9, 0, 30), "S", "Two", 200_000));
        string account = b.Account((D(2026, 3, 1, 10, 5), "S", "One", 200_000), (D(2026, 3, 2, 9, 0), "S", "Two", 200_000), (D(2026, 3, 2, 9, 4), "S", "Three", 200_000));
        foreach (string zip in extendedFirst ? new[] { extended, account } : [account, extended]) StreamingHistory.AddSpotify(b.Store, zip);
        Assert.Equal(["Old", "One", "Three", "Two"], b.Store.StreamedPlays(null, null).Select(s => s.Play.Title).Order());
        Assert.Equal(4, b.Plays);
    }

    [Fact]
    public void The_first_stream_of_an_extended_history_replaces_its_rounded_down_twin()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Account((D(2026, 3, 1, 10, 5), "S", "One", 200_000)));
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 3, 1, 10, 5, 42), "S", "One", 200_000)));
        Assert.Equal(1, b.Plays);
    }

    [Fact]
    public void Says_when_the_extended_history_already_covers_everything()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 1, 1), "S", "One", 200_000), (D(2026, 6, 1), "S", "Two", 200_000)));
        Assert.Equal(0, StreamingHistory.AddSpotify(b.Store, b.Account((D(2026, 3, 1), "S", "Half", 200_000))).Added);
        Assert.Equal(2, b.Plays);
    }

    [Fact]
    public void A_download_that_cant_be_used_changes_nothing()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 3, 1), "S", "One", 200_000)));
        string stamp = StreamingHistory.Stamp(b.Store);
        Assert.Throws<InvalidDataException>(() => StreamingHistory.AddSpotify(b.Store, b.Zip("Userdata.json", "{}")));
        Assert.Throws<InvalidDataException>(() => StreamingHistory.AddSpotify(b.Store, b.Zip("StreamingHistory_music_0.json", "[{\"endTime\":")));   // cut off
        Assert.Throws<InvalidDataException>(() => StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 3, 1), "S", "Skipped", 5_000))));
        Assert.Equal((1, stamp), (b.Plays, StreamingHistory.Stamp(b.Store)));
    }

    // ------------------------------------------------------------------ in the year

    [Fact]
    public void Streams_add_up_with_the_librarys_plays()
    {
        using var b = new Bench();
        var before = b.Year();
        StreamingHistory.AddSpotify(b.Store, b.Extended(
            [.. Enumerable.Range(0, 5).Select(i => (D(2026, 7, 1 + i), "Band A", "Alpha - Remastered 2011", 100_000L)),   // the library's song
             .. Enumerable.Range(0, 50).Select(i => (D(2026, 7, 10, 0, i), "Band S", "Streamed", 60_000L)),
             (D(2026, 7, 11), "Band S", "Streamed", 20_000L),                                                            // minutes, not a play
             (D(2025, 7, 1), "Band S", "Streamed", 60_000L), (D(2027, 1, 1), "Band S", "Streamed", 60_000L)]));          // other years
        var r = b.Year();

        Assert.Equal(before.Totals.Plays + 55, r.Totals.Plays);
        double added = (5 * 100_000 + 50 * 60_000 + 20_000) / 60000.0;                                                   // time listened, not song lengths
        Assert.Equal(before.Totals.Minutes + added, r.Totals.Minutes, 0.11);
        Assert.Equal((3, 3), (r.Totals.Songs, r.Totals.Artists));
        Assert.Equal([("Streamed", 50), ("Alpha", 35), ("Beta", 10)], r.TopSongs.Select(s => (s.Title, s.Plays)));
        Assert.Equal(["Band S", "Band A", "Band B"], r.TopArtists.Select(a => a.Title));
        Assert.Contains(r.TopAlbums, a => a is { Title: "Streamed Album", Plays: 50 });
        Assert.Equal(before.ByMonth[6].Plays + 55, r.ByMonth[6].Plays);
        Assert.Equal(r.Totals.Plays, r.ByMonth.Sum(m => m.Plays));
        Assert.Equal("Streamed", r.SongOfTheSummer!.Title);

        var part = Assert.Single(r.Streaming);
        Assert.Equal(("Spotify", 55), (part.Service, part.Plays));
        Assert.Equal(added, part.Minutes, 0.06);
        Assert.Contains(r.Notes, n => n.Contains("Spotify adds 55 plays"));
    }

    [Fact]
    public void A_song_thats_only_streamed_has_no_track_and_its_artists_genre()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 7, 1), "Band A", "Not Mine", 200_000), (D(2026, 7, 2), "Nobody", "Unknown", 200_000)));
        var r = b.Year();
        Assert.Null(r.TopSongs.Single(s => s.Title == "Not Mine").TrackId);
        Assert.NotNull(r.TopSongs.Single(s => s.Title == "Alpha").TrackId);
        Assert.Equal(31, r.TopGenres.Single(g => g.Title == "Rock").Plays);
        Assert.Contains(r.Notes, n => n.StartsWith("1 played song has no genre"));
    }

    [Fact]
    public void Sections_about_the_library_dont_count_streams()
    {
        using var b = new Bench();
        var before = b.Year();
        StreamingHistory.AddSpotify(b.Store, b.Extended([.. Enumerable.Range(0, 59).Select(i => (D(2026, 7, 1, 1, i), i % 2 == 0 ? "Band A" : "Band S", i % 2 == 0 ? "Quiet" : "Streamed", 60_000L))]));
        var r = b.Year();
        string Of(WrappedReport x) => JsonSerializer.Serialize(new { x.MostObsessed, x.NewDiscoveries, x.NewDiscoverySongs, x.BestNewAdditions, x.MostSkipped, x.ForgottenFavorites, x.Comebacks, x.Discovery });
        Assert.Equal(Of(before), Of(r));
    }

    [Fact]
    public void Playlists_and_the_switch_leave_streams_out()
    {
        using var b = new Bench();
        string Of(WrappedReport x) => JsonSerializer.Serialize(new { x.Totals, x.TopSongs, x.TopArtists, x.ByMonth, x.Streaming, x.Notes });
        string before = Of(b.Year());
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 7, 1), "Band S", "Streamed", 200_000)));
        Assert.NotEqual(before, Of(b.Year()));
        Assert.Equal(before, Of(b.Year(streaming: false)));

        string stamp = StreamingHistory.Stamp(b.Store);
        StreamingHistory.SetOn(b.Store, false);
        Assert.NotEqual(stamp, StreamingHistory.Stamp(b.Store));
        Assert.Equal(before, Of(b.Year()));
        Assert.Empty(b.AllTime().Streaming);
        StreamingHistory.SetOn(b.Store, true);
        Assert.NotEqual(before, Of(b.Year()));
        StreamingHistory.Remove(b.Store, StreamingHistory.Spotify);
        Assert.Equal(before, Of(b.Year()));
        Assert.NotEqual(stamp, StreamingHistory.Stamp(b.Store));
    }

    [Fact]
    public void Left_out_songs_and_artists_are_left_out_of_streams_too()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 7, 1), "Band A", "Alpha", 200_000), (D(2026, 7, 2), "Band A", "Not Mine", 200_000), (D(2026, 7, 3), "Band S", "Streamed", 200_000)));
        b.Store.AddExclusion(ExclusionKinds.Artist, "Band A");
        var r = b.Year();
        Assert.Equal(["Beta", "Streamed"], r.TopSongs.Select(s => s.Title));
        Assert.Equal(1, r.Streaming[0].Plays);
        Assert.Equal(["Beta", "Streamed"], b.AllTime().TopSongs.Select(s => s.Title));
    }

    [Fact]
    public void A_first_year_counts_streams_of_older_songs()
    {
        using var b = new Bench(firstYear: true);
        StreamingHistory.AddSpotify(b.Store, b.Extended([.. Enumerable.Range(0, 12).Select(i => (D(2026, 2, 1 + i), "Band A", i < 3 ? "Alpha" : $"Song {i}", 200_000L))]));
        var r = b.Year();
        Assert.Equal("firstYear", r.Mode);
        Assert.Equal(12, r.Totals.Plays);                                     // only what was streamed: no song was added in 2026
        Assert.Equal("exact", r.TopListsFrom);                               // ten songs, so the lists are this year's
        Assert.Equal(("Alpha", 3), (r.TopSongs[0].Title, r.TopSongs[0].Plays));
        Assert.Equal(12, r.ByMonth[1].Plays);
        Assert.False(r.ByMonth[1].Estimated);
        Assert.Contains("Spotify", ShareFile.FromReport(r, "Me", "1").Note);
    }

    [Fact]
    public void Minutes_compare_with_last_year_only_when_both_count_the_same_services()
    {
        using var b = new Bench();
        void Finalize(WrappedReport last) =>
            b.Store.SaveReport(new ReportRow(2025, D(2026, 1, 2).AddMinutes(last.Streaming.Count), true, JsonSerializer.Serialize(last, WrappedBuilder.Json)));
        WrappedReport Last(params StreamedPart[] parts)
        {
            var r = JsonSerializer.Deserialize<WrappedReport>(JsonSerializer.Serialize(b.Year(streaming: false), WrappedBuilder.Json), WrappedBuilder.Json)!;
            r.Streaming.AddRange(parts);
            return r;
        }
        Finalize(Last());
        Assert.Equal(0, b.Year().Totals.MinutesChangePercent);
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2026, 7, 1), "Band S", "Streamed", 200_000)));
        Assert.Null(b.Year().Totals.MinutesChangePercent);
        Finalize(Last(new StreamedPart("Spotify", 1, 1, D(2025, 12, 1))));
        Assert.NotNull(b.Year().Totals.MinutesChangePercent);
    }

    // ------------------------------------------------------------------ holiday songs

    [Theory]
    // Clear titles, any day of the year.
    [InlineData("All I Want for Christmas Is You", null, 7, true)]
    [InlineData("Let It Snow! Let It Snow! Let It Snow!", null, 7, true)]
    [InlineData("Feliz Navidad", null, 7, true)]
    [InlineData("Santa Tell Me", null, 7, true)]
    [InlineData("It's the Most Wonderful Time of the Year", null, 7, true)]
    [InlineData("This Is Halloween", null, 7, true)]
    [InlineData("Marshmallow World", "Christmas (Deluxe)", 7, true)]
    // Only in their season.
    [InlineData("Joy To The World", null, 12, true)]
    [InlineData("Joy To The World", null, 7, false)]
    [InlineData("Thriller", null, 10, true)]
    [InlineData("Thriller", null, 12, false)]
    // Ordinary songs, even in December or October.
    [InlineData("Santa Monica", null, 12, false)]
    [InlineData("Hells Bells", null, 12, false)]
    [InlineData("Holiday", null, 12, false)]
    [InlineData("Snow (Hey Oh)", null, 12, false)]
    [InlineData("Monster", "Awake", 10, false)]
    [InlineData("Free", null, 12, false)]
    public void Finds_holiday_songs_by_title(string title, string? album, int month, bool expected) =>
        Assert.Equal(expected, new HolidaySongs().Is(new StreamedPlay(D(2026, month, 15), title, "Someone", album, 200_000)));

    [Fact]
    public void Holiday_songs_are_left_out_when_asked()
    {
        using var b = new Bench();
        StreamingHistory.AddSpotify(b.Store, b.Account((D(2026, 7, 1), "Band S", "Streamed", 200_000), (D(2026, 12, 1), "Band C", "Last Christmas", 200_000),
            (D(2026, 12, 2), "Band C", "Last Christmas", 200_000), (D(2026, 12, 3), "Band C", "Jingle Bells", 10_000)));
        var with = b.Year();
        string stamp = StreamingHistory.Stamp(b.Store);
        Assert.Equal(0, with.Streaming[0].HolidayPlays);
        Assert.Equal([("Last Christmas", "Band C", 2)], StreamingHistory.FoundHolidays(b.Store));

        StreamingHistory.SetLeaveOutHolidays(b.Store, true);
        Assert.NotEqual(stamp, StreamingHistory.Stamp(b.Store));
        var without = b.Year();
        Assert.Equal(with.Totals.Plays - 2, without.Totals.Plays);
        Assert.Equal(with.Totals.Minutes - 410_000 / 60000.0, without.Totals.Minutes, 0.11);       // the short stream's minutes too
        Assert.DoesNotContain(without.TopSongs, s => s.Title == "Last Christmas");
        Assert.Equal((1, 2), (without.Streaming[0].Plays, without.Streaming[0].HolidayPlays));
        Assert.Contains(without.Notes, n => n.Contains("2 more plays of holiday songs there are left out."));
        Assert.Equal((1, 2), (b.AllTime().Streaming[0].Plays, b.AllTime().Streaming[0].HolidayPlays));

        StreamingHistory.SetLeaveOutHolidays(b.Store, false);
        Assert.Equal(with.Totals.Plays, b.Year().Totals.Plays);
    }

    // ------------------------------------------------------------------ all time, storage

    [Fact]
    public void All_time_counts_every_stream()
    {
        using var b = new Bench();
        var before = b.AllTime();
        StreamingHistory.AddSpotify(b.Store, b.Extended((D(2019, 7, 1), "Band A", "Alpha", 60_000), (D(2026, 7, 1), "Band A", "Alpha", 60_000),
            (D(2016, 7, 1), "Band S", "Streamed", 60_000), (D(2016, 7, 2), "Band S", "Streamed", 15_000)));
        var r = b.AllTime();
        Assert.Equal(before.Totals.Plays + 3, r.Totals.Plays);
        Assert.Equal(before.Totals.Minutes + 3.25, r.Totals.Minutes, 0.11);
        Assert.Equal((before.Totals.Songs + 1, before.Totals.Artists + 1), (r.Totals.Songs, r.Totals.Artists));
        Assert.Equal(("Alpha", 132), (r.TopSongs[0].Title, r.TopSongs[0].Plays));
        Assert.Contains(r.TopArtists, a => a is { Title: "Band S", Plays: 1 });
        Assert.Equal(JsonSerializer.Serialize(before.Finds), JsonSerializer.Serialize(r.Finds));
        Assert.Equal(3, Assert.Single(r.Streaming).Plays);
        Assert.True(r.Years.Single(y => y.Year == 2026).Streamed);
        Assert.False(r.Years.Single(y => y.Year == 2025).Streamed);
    }

    [Fact]
    public void A_profile_from_before_streaming_is_upgraded()
    {
        using var tmp = new TempFolder();
        RewoundStore.Open(tmp.Path).Dispose();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(tmp.Path, RewoundStore.FileName)};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DROP TABLE streamed_play; PRAGMA user_version = 5;";
            cmd.ExecuteNonQuery();
        }
        using var store = RewoundStore.Open(tmp.Path);
        Assert.Empty(store.StreamedServices());
        Assert.True(StreamingHistory.IsOn(store));
    }
}
