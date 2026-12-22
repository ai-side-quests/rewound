using Rewound.Core.Storage;

namespace Rewound.Core.Counting;

/// <summary>Which counts to trust (Settings → Count source, SPEC §11).</summary>
public enum CountSource { Max, PhoneOnly, ITunesOnly }

public enum IntervalKind
{
    /// <summary>Plays between two snapshots the song was in.</summary>
    Tracked,
    /// <summary>A song added after the previous snapshot: all its plays happened since then.</summary>
    NewSong,
    /// <summary>Plays before Rewound first saw the song, spread from the day it was added. Used only in first-year mode.</summary>
    Backfill,
}

/// <summary>Some plays (and phone skips) that happened between <see cref="From"/> and <see cref="To"/>.</summary>
public sealed record PlayInterval(long TrackId, DateTimeOffset From, DateTimeOffset To, int Plays, int Skips, IntervalKind Kind)
{
    public double Days => Math.Max((To - From).TotalDays, 0);
}

/// <summary>One song's counted history.</summary>
public sealed class TrackCount
{
    public required long TrackId { get; init; }
    public List<PlayInterval> Intervals { get; } = [];

    /// <summary>The counted all-time total after each snapshot the song was in (resets absorbed).</summary>
    public Dictionary<long, int> ValueAt { get; } = [];

    /// <summary>Plays Rewound found when it first saw the song (not attributed to any interval unless backfilled).</summary>
    public int Baseline { get; set; }
    public DateTimeOffset? FirstSeen { get; set; }
    public int Total { get; set; }
    public int Skips { get; set; }

    /// <summary>Count increases that weren't listening: the song was last played before the gap began (plays copied onto it).</summary>
    public int CopiedPlays { get; set; }

    /// <summary>
    /// Count increases too big to be listening: more plays than the song's length fits into the time they had
    /// (typically a damaged file the phone "finishes" instantly, again and again).
    /// </summary>
    public int ImpossiblePlays { get; set; }

    /// <summary><see cref="CopiedPlays"/> and <see cref="ImpossiblePlays"/> as they stood after each snapshot.</summary>
    internal Dictionary<long, (int Copied, int Impossible)> NotListenedAt { get; } = [];

    /// <summary>The counted total at the last snapshot at or before <paramref name="at"/>; 0 before the song was seen.</summary>
    public int ValueAsOf(IReadOnlyList<SnapshotRow> snapshots, DateTimeOffset at) =>
        LastSeen(snapshots, at) is { } id ? ValueAt[id] : 0;

    /// <summary>
    /// All-time plays as of <paramref name="at"/>. Copied plays are in it (the song was played, on another copy);
    /// impossible ones aren't.
    /// </summary>
    public int AllTimePlaysAsOf(IReadOnlyList<SnapshotRow> snapshots, DateTimeOffset at) =>
        LastSeen(snapshots, at) is { } id ? Math.Max(0, ValueAt[id] - NotListenedAt[id].Impossible) : 0;

    /// <summary>
    /// Plays of this copy, since it entered the library: plays copied from another copy (a re-bought song) happened
    /// before that, so they're out too.
    /// </summary>
    public int PlaysSinceOwnedAsOf(IReadOnlyList<SnapshotRow> snapshots, DateTimeOffset at) =>
        LastSeen(snapshots, at) is { } id ? Math.Max(0, ValueAt[id] - NotListenedAt[id].Impossible - NotListenedAt[id].Copied) : 0;

    long? LastSeen(IReadOnlyList<SnapshotRow> snapshots, DateTimeOffset at)
    {
        long? id = null;
        foreach (var s in snapshots)
        {
            if (s.TakenAt > at) break;
            if (ValueAt.ContainsKey(s.Id)) id = s.Id;
        }
        return id;
    }
}

/// <summary>
/// SPEC §6: turns all-time counts at each snapshot into plays between snapshots.
///
/// The count of a song at a snapshot is the larger of its phone and iTunes counts, never their sum: after a sync iTunes
/// already includes the phone's plays. A count that goes down means the counter restarted (the phone was restored or
/// replaced, or the song re-added), so everything after the drop is new plays: <c>delta = new</c>. That rule is applied to
/// each source before taking the larger, so a reset phone isn't hidden behind iTunes' older, higher count.
/// A song missing from a snapshot contributes nothing; when it comes back, it's compared with its last count.
/// A song seen for the first time counts all its plays only if it was added after the previous snapshot; otherwise its
/// first count is a baseline (it existed, Rewound just hadn't seen it yet).
/// A rise that can't be listening isn't counted: plays copied onto the song (last played before the gap began, or,
/// when it's first seen, before it entered the library), and
/// more plays than fit end to end between when the count was last seen and when the song was last played.
/// </summary>
public static class PlayCounter
{
    /// <summary>Clock slack when comparing a last-played date with a snapshot time.</summary>
    static readonly TimeSpan CopiedPlaysTolerance = TimeSpan.FromHours(1);

    /// <summary>Clock slack when fitting plays into the time they had.</summary>
    static readonly TimeSpan PlayTimeTolerance = TimeSpan.FromMinutes(10);

    /// <summary>Songs shorter than this (or of unknown length) aren't checked for impossible plays.</summary>
    const long MinCheckedDurationMs = 30_000;

    public static Dictionary<long, TrackCount> CountAll(
        IReadOnlyList<SnapshotRow> snapshots,
        IReadOnlyList<ObservationRow> observations,
        IReadOnlyDictionary<long, DateTimeOffset?> ownedSince,
        CountSource mode = CountSource.Max,
        IReadOnlyDictionary<long, long>? durationsMs = null)
    {
        var ordered = snapshots.OrderBy(s => s.TakenAt).ThenBy(s => s.Id).ToList();
        var result = new Dictionary<long, TrackCount>();
        foreach (var group in observations.GroupBy(o => o.TrackId))
        {
            var bySnapshot = group.ToDictionary(o => o.SnapshotId);
            result[group.Key] = Count(ordered, group.Key, ownedSince.GetValueOrDefault(group.Key), bySnapshot, mode,
                durationsMs?.GetValueOrDefault(group.Key) ?? 0);
        }
        return result;
    }

    /// <param name="snapshots">Every snapshot, oldest first (not only the ones the song is in).</param>
    /// <param name="owned">When the song entered the library (earliest of added and purchased), if known.</param>
    /// <param name="durationMs">The song's length, for the impossible-plays check (0: unknown, not checked).</param>
    public static TrackCount Count(
        IReadOnlyList<SnapshotRow> snapshots, long trackId, DateTimeOffset? owned,
        IReadOnlyDictionary<long, ObservationRow> bySnapshot, CountSource mode, long durationMs = 0)
    {
        var result = new TrackCount { TrackId = trackId };
        var phone = new Counter();
        var phoneSkips = new Counter();
        var itunes = new Counter();
        int? prevValue = null, prevSkips = null;
        DateTimeOffset prevAt = default;
        bool usePhone = mode != CountSource.ITunesOnly, useITunes = mode != CountSource.PhoneOnly;

        for (int n = 0; n < snapshots.Count; n++)
        {
            var snap = snapshots[n];
            if (!bySnapshot.TryGetValue(snap.Id, out var obs)) continue;

            // When each source last saw this song, before this snapshot: plays it gained happened after that.
            var phoneSeenAt = phone.SeenAt;
            var itunesSeenAt = itunes.SeenAt;
            int? phoneBefore = phone.Total, itunesBefore = itunes.Raw;
            if (obs.PhonePlays is { } p) phone.Observe(p, snap.TakenAt);
            if (obs.PhoneSkips is { } sk) phoneSkips.Observe(sk, snap.TakenAt);
            if (obs.ITunesPlays is { } i) itunes.Observe(i, snap.TakenAt);

            int? value = mode switch
            {
                CountSource.PhoneOnly => phone.Total,
                CountSource.ITunesOnly => itunes.Total,
                _ => phone.Total is null && itunes.Total is null ? null : Math.Max(phone.Total ?? 0, itunes.Raw ?? 0),
            };
            if (value is not { } v) continue;    // nothing from the trusted source in this snapshot
            int skips = phoneSkips.Total ?? 0;

            if (prevValue is null)
            {
                result.FirstSeen = snap.TakenAt;
                // The last snapshot that read every source this song is in now: an iTunes-only snapshot can't have
                // seen a song that so far exists only on the phone.
                bool fromPhone = usePhone && obs.PhonePlays != null, fromITunes = useITunes && obs.ITunesPlays != null;
                SnapshotRow? seenBefore = null;
                for (int b = n - 1; b >= 0 && seenBefore is null; b--)
                    if ((!fromPhone || snapshots[b].HasPhone) && (!fromITunes || snapshots[b].HasITunes)) seenBefore = snapshots[b];
                // New since the previous snapshot, unless its plays are older than that snapshot (copied, see below).
                bool addedSincePrevious = seenBefore != null && owned is { } o1 && o1 > seenBefore.TakenAt
                    && !(obs.LastPlayed is { } flp && flp < seenBefore.TakenAt - CopiedPlaysTolerance);
                if (v > 0 && owned is { } o0 && obs.LastPlayed is { } played && played < o0 - CopiedPlaysTolerance)
                {
                    // Last played before this copy was in the library (a re-bought song that took over the old
                    // copy's count): all of it was listened to on the other copy.
                    result.Baseline = v;
                    result.CopiedPlays += v;
                }
                else if (addedSincePrevious)
                {
                    var since = Clamp(owned!.Value, seenBefore!.TakenAt, snap.TakenAt);
                    int plays = v;
                    if (!Fits(plays, since, snap.TakenAt, obs.LastPlayed, durationMs))
                    {
                        result.ImpossiblePlays += plays;
                        plays = 0;
                    }
                    if (plays > 0 || skips > 0)
                        result.Intervals.Add(new PlayInterval(trackId, since, snap.TakenAt, plays, skips, IntervalKind.NewSong));
                }
                else
                {
                    result.Baseline = v;
                    if ((v > 0 || skips > 0) && owned is { } o2 && o2 < snap.TakenAt)
                        result.Intervals.Add(new PlayInterval(trackId, o2, snap.TakenAt, v, skips, IntervalKind.Backfill));
                }
            }
            else
            {
                // Resets were absorbed per source above, so the combined count only goes down when iTunes was
                // ahead of the phone and then went back (an old library reopened, NOTES §1). That's no plays, and
                // counting continues from the lower value so the phone's next plays aren't swallowed.
                int delta = Math.Max(0, v - prevValue.Value);
                int skipDelta = Math.Max(0, skips - (prevSkips ?? 0));

                // A count can't rise from listening if the song was last played before the gap began: those plays
                // were copied onto it (e.g. pushed onto a re-bought copy). Count it as a correction, not plays.
                // The gap begins when the source whose count rose last saw the song (or, if it never had, when that
                // source was last read): plays made on the phone after the last phone snapshot are real even if an
                // iTunes-only snapshot came in between.
                DateTimeOffset? gapStart = null;
                if (usePhone && phone.Total > (phoneBefore ?? 0))
                    gapStart = phoneSeenAt ?? LastRead(snapshots, n, s => s.HasPhone) ?? prevAt;
                if (useITunes && itunes.Raw > (itunesBefore ?? 0))
                    gapStart = Earliest(gapStart, itunesSeenAt ?? LastRead(snapshots, n, s => s.HasITunes) ?? prevAt);
                if (delta > 0 && obs.LastPlayed is { } lp && lp < (gapStart ?? prevAt) - CopiedPlaysTolerance)
                {
                    result.CopiedPlays += delta;
                    delta = 0;
                }
                if (!Fits(delta, gapStart ?? prevAt, snap.TakenAt, obs.LastPlayed, durationMs))
                {
                    result.ImpossiblePlays += delta;
                    delta = 0;
                }
                if (delta > 0 || skipDelta > 0)
                    result.Intervals.Add(new PlayInterval(trackId, prevAt, snap.TakenAt, delta, skipDelta, IntervalKind.Tracked));
            }

            prevValue = v;
            prevSkips = skips;
            prevAt = snap.TakenAt;
            result.ValueAt[snap.Id] = v;
            result.NotListenedAt[snap.Id] = (result.CopiedPlays, result.ImpossiblePlays);
        }

        result.Total = prevValue ?? 0;
        result.Skips = prevSkips ?? 0;
        return result;
    }

    /// <summary>
    /// Whether <paramref name="plays"/> plays fit end to end in the time they had: from <paramref name="since"/> (when the
    /// count was last seen) to the last play if it falls in the gap, else to <paramref name="until"/> (this snapshot).
    /// One extra play is allowed for a play already under way at <paramref name="since"/>.
    /// </summary>
    static bool Fits(int plays, DateTimeOffset since, DateTimeOffset until, DateTimeOffset? lastPlayed, long durationMs)
    {
        if (plays <= 1 || durationMs < MinCheckedDurationMs) return true;
        var end = lastPlayed is { } lp && lp > since && lp < until ? lp : until;
        double room = (end - since + PlayTimeTolerance).TotalMilliseconds;
        return plays <= Math.Floor(room / durationMs) + 1;
    }

    static DateTimeOffset? LastRead(IReadOnlyList<SnapshotRow> snapshots, int before, Func<SnapshotRow, bool> reads)
    {
        for (int b = before - 1; b >= 0; b--)
            if (reads(snapshots[b])) return snapshots[b].TakenAt;
        return null;
    }

    static DateTimeOffset Earliest(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x < b ? x : b;

    static DateTimeOffset Clamp(DateTimeOffset v, DateTimeOffset min, DateTimeOffset max) => v < min ? min : v > max ? max : v;

    /// <summary>
    /// One source's counter, made continuous across resets: when the raw count drops, the counter restarted,
    /// so the new raw count is added on top of the total so far (SPEC §6 "delta = new").
    /// </summary>
    sealed class Counter
    {
        int _offset;
        public int? Raw { get; private set; }
        public int? Total { get; private set; }
        public DateTimeOffset? SeenAt { get; private set; }

        public void Observe(int raw, DateTimeOffset at)
        {
            if (Raw is { } last && raw < last) _offset = Total!.Value;
            Raw = raw;
            Total = _offset + raw;
            SeenAt = at;
        }
    }
}
