using Rewound.Core.Counting;
using Rewound.Core.Storage;

namespace Rewound.Tests;

/// <summary>SPEC §6, rule by rule. Each case is a song's counts at a run of snapshots (days after 01/01/2026, noon UTC).</summary>
public class PlayCounterTests
{
    static readonly DateTimeOffset Day0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>One snapshot: its day, and the song's phone and iTunes counts in it (both null = song not in that snapshot).</summary>
    public sealed record P(int Day, int? Phone = null, int? ITunes = null, int? LastPlayedDay = null, int? Skips = null, long Device = 1, string? Source = null);

    static TrackCount Run(CountSource mode, int? ownedDay, params P[] points)
    {
        var snapshots = points.Select((p, i) => new SnapshotRow(i + 1, Day0.AddDays(p.Day),
            p.Source ?? (p.Phone != null && p.ITunes != null ? "both" : p.ITunes != null ? "itunes" : "phone"), p.Device, "manual", null)).ToList();
        var obs = points.Select((p, i) => (p, id: (long)(i + 1)))
            .Where(x => x.p.Phone != null || x.p.ITunes != null)
            .ToDictionary(x => x.id, x => new ObservationRow(x.id, 7, x.p.Phone, x.p.Skips, x.p.ITunes,
                x.p.LastPlayedDay is { } lp ? Day0.AddDays(lp) : null, null));
        return PlayCounter.Count(snapshots, 7, ownedDay is { } o ? Day0.AddDays(o) : null, obs, mode);
    }

    static int Plays(TrackCount c, IntervalKind? kind = null) => c.Intervals.Where(i => kind is null || i.Kind == kind).Sum(i => i.Plays);

    public static TheoryData<string, CountSource, int?, P[], int> Cases => new()
    {
        // name, mode, owned day, snapshots, expected plays counted between snapshots (Tracked + NewSong)
        { "rising counts add up", CountSource.Max, -100, [new(0, 10), new(10, 15), new(20, 22)], 12 },
        { "first snapshot is a baseline", CountSource.Max, -100, [new(0, 50)], 0 },
        { "phone and iTunes are never added", CountSource.Max, -100, [new(0, 10, 10), new(10, 15, 15)], 5 },
        { "the larger count wins", CountSource.Max, -100, [new(0, 10, 12), new(10, 15, 14)], 3 },
        { "unsynced phone plays count now, iTunes catches up later without double counting", CountSource.Max, -100,
            [new(0, 10, 10), new(10, 20, 10), new(20, 20, 20)], 10 },
        { "reset: count drops, everything after is new", CountSource.PhoneOnly, -100, [new(0, 100), new(10, 5)], 5 },
        { "reset then more plays", CountSource.PhoneOnly, -100, [new(0, 100), new(10, 5), new(20, 9)], 9 },
        { "phone reset isn't hidden behind iTunes' older count", CountSource.Max, -100, [new(0, 100, 100), new(10, 5, 100)], 5 },
        { "song missing from a snapshot contributes nothing", CountSource.Max, -100, [new(0, 10), new(10), new(20, 15)], 5 },
        { "song deleted: no negative plays", CountSource.Max, -100, [new(0, 10), new(10)], 0 },
        { "old song first seen later is a baseline", CountSource.Max, -100, [new(0), new(10, 40)], 0 },
        { "song added after the previous snapshot: all its plays are new", CountSource.Max, 5, [new(0), new(10, 40)], 40 },
        { "iTunes reopened an older library: no plays, and later phone plays still count", CountSource.Max, -100,
            [new(0, 50, 80), new(10, 55, 60), new(20, 65, 60)], 5 },
        { "iTunes-only counting with a reset", CountSource.ITunesOnly, -100, [new(0, null, 50), new(10, null, 3)], 3 },
        { "phone-only counting ignores iTunes", CountSource.PhoneOnly, -100, [new(0, 10, 90), new(10, 12, 99)], 2 },
        { "plays copied onto a song (last played before the gap) aren't listening", CountSource.Max, -100,
            [new(0, 0, null, 0), new(10, null, 64, -400)], 0 },
        { "a new phone that starts from zero keeps counting", CountSource.Max, -100,
            [new(0, 100, Device: 1), new(10, 0, Device: 2), new(20, 7, Device: 2)], 7 },
        { "a new phone restored from a backup doesn't count old plays again", CountSource.Max, -100,
            [new(0, 100, Device: 1), new(10, 100, Device: 2), new(20, 104, Device: 2)], 4 },
        { "phone plays from before an iTunes-only snapshot (not synced yet) aren't mistaken for copied plays", CountSource.Max, -100,
            [new(0, 10, null, 0), new(10, null, 10, 0), new(20, 12, 10, 8)], 2 },
        { "a song newly synced to the phone and played before an iTunes-only snapshot counts", CountSource.Max, -100,
            [new(0), new(10, null, 2, 9), new(20, 3, 2, 8)], 1 },
        { "a song bought on the phone around an iTunes-only snapshot is still new", CountSource.Max, 5,
            [new(0), new(7, Source: "itunes"), new(10, 40, LastPlayedDay: 6)], 40 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Counts_plays_between_snapshots(string name, CountSource mode, int? ownedDay, P[] points, int expected)
    {
        var c = Run(mode, ownedDay, points);
        Assert.True(expected == Plays(c, IntervalKind.Tracked) + Plays(c, IntervalKind.NewSong),
            $"{name}: expected {expected}, got {Plays(c, IntervalKind.Tracked) + Plays(c, IntervalKind.NewSong)}");
    }

    [Fact]
    public void Missing_snapshot_spreads_the_delta_over_the_whole_gap()
    {
        var c = Run(CountSource.Max, -100, new P(0, 10), new P(10), new P(20, 15));
        var iv = Assert.Single(c.Intervals, i => i.Kind == IntervalKind.Tracked);
        Assert.Equal(Day0, iv.From);
        Assert.Equal(Day0.AddDays(20), iv.To);
    }

    [Fact]
    public void New_song_interval_starts_when_it_was_added()
    {
        var c = Run(CountSource.Max, 5, new P(0), new P(10, 40));
        var iv = Assert.Single(c.Intervals);
        Assert.Equal(IntervalKind.NewSong, iv.Kind);
        Assert.Equal(Day0.AddDays(5), iv.From);
    }

    [Fact]
    public void First_sighting_with_a_known_add_date_is_backfilled_for_first_year_mode()
    {
        var c = Run(CountSource.Max, -30, new P(0, 25));
        Assert.Equal(25, c.Baseline);
        var iv = Assert.Single(c.Intervals);
        Assert.Equal(IntervalKind.Backfill, iv.Kind);
        Assert.Equal(Day0.AddDays(-30), iv.From);
    }

    [Fact]
    public void Copied_plays_are_reported()
    {
        var c = Run(CountSource.Max, -100, new P(0, 0, null, 0), new P(10, null, 64, -400));
        Assert.Equal(64, c.CopiedPlays);
        Assert.Equal(64, c.Total);
    }

    [Fact]
    public void Plays_older_than_the_copy_arent_plays_of_it_when_first_seen()
    {
        // Added on day -20, but last played on day -400: a re-bought song that took over the old copy's count.
        var c = Run(CountSource.Max, -20, new P(0, 64, null, -400), new P(10, 67, null, 9));
        Assert.Equal(64, c.CopiedPlays);
        var iv = Assert.Single(c.Intervals);
        Assert.Equal((IntervalKind.Tracked, 3), (iv.Kind, iv.Plays));
        Assert.Equal(67, c.Total);
    }

    // A 4:26 song, as in a real case: a damaged file the phone "finished" 281 times in under two hours.
    const long SongMs = 266_631;

    /// <summary>Snapshots at the given hours after Day0, with phone counts (-1: not in it) and last-played hours.</summary>
    static TrackCount RunHours(long durationMs, int? ownedHour, params (double Hour, int Phone, double? LastPlayedHour)[] points)
    {
        var snapshots = points.Select((p, i) => new SnapshotRow(i + 1, Day0.AddHours(p.Hour), "phone", 1, "manual", null)).ToList();
        var obs = points.Select((p, i) => new ObservationRow(i + 1, 7, p.Phone, 0, null,
            p.LastPlayedHour is { } lp ? Day0.AddHours(lp) : null, null))
            .Where(o => o.PhonePlays >= 0).ToDictionary(o => o.SnapshotId);
        return PlayCounter.Count(snapshots, 7, ownedHour is { } o ? Day0.AddHours(o) : null, obs, CountSource.Max, durationMs);
    }

    [Fact]
    public void Plays_that_cant_fit_before_the_last_play_are_not_counted()
    {
        // Count 9 at 8:11 PM; 290 the next evening, last played at 9:53 PM: 281 plays in 1 h 42 min.
        var c = RunHours(SongMs, -1000, (20.18, 9, -3000), (44, 290, 21.9));
        Assert.Equal(0, Plays(c, IntervalKind.Tracked));
        Assert.Equal(281, c.ImpossiblePlays);
        Assert.Equal(290, c.Total);                                  // later plays count from the new value
        var later = RunHours(SongMs, -1000, (20.18, 9, -3000), (44, 290, 21.9), (68, 293, 60));
        Assert.Equal(3, Plays(later, IntervalKind.Tracked));
    }

    [Fact]
    public void Plays_that_cant_fit_in_the_gap_are_not_counted_even_without_a_last_played_date()
    {
        var c = RunHours(SongMs, -1000, (0, 10, null), (2, 60, null));    // 50 plays of 4:26 in 2 hours
        Assert.Equal(0, Plays(c, IntervalKind.Tracked));
        Assert.Equal(50, c.ImpossiblePlays);
    }

    [Theory]
    [InlineData(25)]     // 25 plays in 1 h 42 min of a 4:26 song: just fits (with a play already under way)
    [InlineData(20)]
    public void Heavy_but_possible_listening_counts(int plays)
    {
        var c = RunHours(SongMs, -1000, (20.18, 9, -3000), (44, 9 + plays, 21.9));
        Assert.Equal(plays, Plays(c, IntervalKind.Tracked));
        Assert.Equal(0, c.ImpossiblePlays);
    }

    [Fact]
    public void A_day_on_repeat_counts_and_unknown_lengths_are_not_checked()
    {
        Assert.Equal(300, Plays(RunHours(SongMs, -1000, (0, 0, null), (24, 300, 23.9)), IntervalKind.Tracked));       // 22 hours of one song
        Assert.Equal(281, Plays(RunHours(0, -1000, (20.18, 9, null), (21, 290, null)), IntervalKind.Tracked));         // no length: no check
    }

    [Fact]
    public void A_new_song_with_impossible_plays_counts_none()
    {
        var c = RunHours(SongMs, 1, (0, -1, null), (3, 100, 2.5));   // added at 1:00, 100 plays by 2:30
        Assert.Equal(0, Plays(c));
        Assert.Equal(100, c.ImpossiblePlays);
        Assert.Equal(5, Plays(RunHours(SongMs, 1, (0, -1, null), (3, 5, 2.5)), IntervalKind.NewSong));
    }

    [Fact]
    public void Skips_are_counted_like_plays()
    {
        var c = Run(CountSource.Max, -100, new P(0, 10, Skips: 2), new P(10, 12, Skips: 5));
        Assert.Equal(3, c.Intervals.Where(i => i.Kind != IntervalKind.Backfill).Sum(i => i.Skips));
    }

    [Fact]
    public void Value_as_of_follows_the_counted_total()
    {
        var points = new P[] { new(0, 100), new(10, 5), new(20, 9) };
        var c = Run(CountSource.PhoneOnly, -100, points);
        var snapshots = points.Select((p, i) => new SnapshotRow(i + 1, Day0.AddDays(p.Day), "phone", 1, "manual", null)).ToList();
        Assert.Equal(100, c.ValueAsOf(snapshots, Day0.AddDays(1)));
        Assert.Equal(109, c.ValueAsOf(snapshots, Day0.AddDays(30)));
        Assert.Equal(0, c.ValueAsOf(snapshots, Day0.AddDays(-1)));
    }
}
