using Rewound.Core.Library;
using Rewound.Core.Storage;
using Rewound.Core.Text;

namespace Rewound.Core.Snapshots;

public sealed record SnapshotRequest(
    LibraryRead? Phone,
    LibraryRead? ITunes,
    DeviceRow? Device,
    string Kind,
    string? Note = null,
    string? SourceOverride = null,
    DateTimeOffset? TakenAt = null);

public sealed record SnapshotResult(
    SnapshotRow Snapshot,
    int Tracks,
    int NewTracks,
    int PhoneTracks,
    int ITunesTracks,
    int PairedById,
    int PairedByName,
    int PhoneOnly,
    int ITunesOnly,
    ResetEventRow? Reset,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Records a snapshot: every song's phone and/or iTunes play count at one moment (SPEC §5).
/// Phone and iTunes copies of a song are paired by ID (phone item_store.sync_id = iTunes Persistent ID, NOTES §3),
/// then by normalized artist/title and closest duration. Everything is written in one transaction.
/// </summary>
public sealed class SnapshotService(RewoundStore store)
{
    /// <summary>Copies further apart than this aren't treated as the same recording.</summary>
    const long DurationToleranceMs = 5000;

    /// <summary>SPEC §6: when at least this share of a phone's played songs drop at once, the phone was reset or replaced.</summary>
    public const double WholeDeviceResetShare = 0.60;

    public SnapshotResult Take(SnapshotRequest req)
    {
        if (req.Phone is null && req.ITunes is null) throw new ArgumentException("A snapshot needs the phone, iTunes, or both.");
        if (req.Phone is not null && req.Device is null) throw new ArgumentException("A phone snapshot needs the phone's device.");

        string source = req.SourceOverride ?? (req.Phone, req.ITunes) switch
        {
            ({ }, { }) => SnapshotSources.Both,
            ({ }, null) => SnapshotSources.Phone,
            _ => SnapshotSources.ITunes,
        };
        var takenAt = req.TakenAt ?? req.Phone?.ReadAt ?? req.ITunes!.ReadAt;

        return store.InTransaction(() =>
        {
            var warnings = new List<string>();
            var pairs = Pair(req.Phone?.Tracks ?? [], req.ITunes?.Tracks ?? [], out int byId, out int byName);
            var catalog = new Catalog(store.Tracks());
            var snapshot = store.InsertSnapshot(takenAt, source, req.Phone is null ? null : req.Device!.Id, req.Kind, req.Note);

            int newTracks = 0;
            var observations = new List<ObservationRow>(pairs.Count);
            var phoneMap = new Dictionary<string, long>();
            var itunesMap = new Dictionary<string, long>();
            var used = new HashSet<long>();

            foreach (var (phone, itunes) in pairs)
            {
                var track = catalog.Resolve(phone, itunes, used);
                if (track is null)
                {
                    track = new TrackRow { FirstSeen = takenAt };
                    Refresh(track, phone, itunes);
                    store.InsertTrack(track);
                    catalog.Add(track);
                    newTracks++;
                }
                else
                {
                    catalog.Reindex(track, () => Refresh(track, phone, itunes));
                    store.UpdateTrack(track);
                }
                used.Add(track.Id);
                if (phone?.PhonePid is { } pp) phoneMap[pp] = track.Id;
                if (itunes?.ITunesPid is { } ip) itunesMap[ip] = track.Id;

                observations.Add(new ObservationRow(
                    snapshot.Id, track.Id,
                    phone?.Plays, phone?.Skips, itunes?.Plays,
                    AppleTime.Latest(phone?.LastPlayed, itunes?.LastPlayed),
                    itunes?.Rating ?? phone?.Rating,
                    phone is null ? null : phone.ITunesPid != null));
            }
            store.InsertObservations(observations);

            if (req.Phone != null) SavePlaylists(snapshot.Id, "phone", req.Phone.Playlists, phoneMap);
            if (req.ITunes != null) SavePlaylists(snapshot.Id, "itunes", req.ITunes.Playlists, itunesMap);

            var reset = req.Phone is null ? null : DetectReset(snapshot, observations);
            if (reset != null) warnings.Add("Looks like this phone was restored or replaced. Your history is safe.");

            return new SnapshotResult(snapshot, pairs.Count, newTracks,
                req.Phone?.Tracks.Count ?? 0, req.ITunes?.Tracks.Count ?? 0, byId, byName,
                pairs.Count(p => p.itunes is null), pairs.Count(p => p.phone is null), reset, warnings);
        });
    }

    void SavePlaylists(long snapshotId, string side, IReadOnlyList<LibraryPlaylist> playlists, Dictionary<string, long> map)
    {
        foreach (var group in playlists.GroupBy(p => p.Name))
        {
            // Two playlists with the same name (the prototype's "(from iPhone)" mess aside): keep them all, merged.
            var ids = group.SelectMany(p => p.TrackIds).Select(id => map.GetValueOrDefault(id)).Where(id => id != 0).Distinct().ToList();
            store.InsertPlaylistSeen(new PlaylistSeenRow(snapshotId, side, group.Key, ids));
        }
    }

    /// <summary>SPEC §6 "whole-device resets": most of the phone's played songs dropped since its last snapshot.</summary>
    ResetEventRow? DetectReset(SnapshotRow snapshot, List<ObservationRow> now)
    {
        var previous = store.Snapshots()
            .Where(s => s.Id != snapshot.Id && s.HasPhone && s.DeviceId == snapshot.DeviceId && s.TakenAt <= snapshot.TakenAt)
            .LastOrDefault();
        if (previous is null) return null;

        var before = store.Observations(previous.Id).Where(o => o.PhonePlays > 0).ToDictionary(o => o.TrackId, o => o.PhonePlays!.Value);
        if (before.Count < 10) return null;
        int dropped = 0;
        foreach (var o in now)
        {
            if (o.PhonePlays is not { } p || !before.TryGetValue(o.TrackId, out var old)) continue;
            if (p < old) dropped++;
        }
        // Songs that vanished from the phone entirely count as dropped too: a restore without music does that.
        var onPhone = now.Where(o => o.PhonePlays != null).Select(o => o.TrackId).ToHashSet();
        int vanished = before.Keys.Count(id => !onPhone.Contains(id));
        double share = (double)(dropped + vanished) / before.Count;
        if (share < WholeDeviceResetShare) return null;

        string reason = $"{dropped + vanished} of {before.Count} played songs dropped since {previous.TakenAt.LocalDateTime:MM/dd/yyyy}";
        store.InsertResetEvent(snapshot.DeviceId, snapshot.TakenAt, snapshot.Id, reason);
        return store.ResetEvents().Last();
    }

    /// <summary>Updates a track's details from this snapshot: iTunes metadata wins (it's what the user edits), dates keep the earliest.</summary>
    static void Refresh(TrackRow t, LibraryTrack? phone, LibraryTrack? itunes)
    {
        var meta = itunes ?? phone!;
        t.Title = meta.Title;
        t.Artist = meta.Artist;
        t.Album = meta.Album;
        t.AlbumArtist = meta.AlbumArtist;
        t.Genre = meta.Genre.Length > 0 ? meta.Genre : (phone?.Genre ?? t.Genre);
        if (meta.DurationMs > 0) t.DurationMs = ExactLength(meta.DurationMs, phone?.DurationMs ?? 0, t.DurationMs);
        t.Key = TrackKey.For(t.Artist, t.Title, t.Album);
        t.DateAdded = AppleTime.Earliest(t.DateAdded, AppleTime.Earliest(phone?.DateAdded, itunes?.DateAdded));
        t.DatePurchased = AppleTime.Earliest(t.DatePurchased, AppleTime.Earliest(phone?.DatePurchased, itunes?.DatePurchased));
        if (phone?.PhonePid != null) t.PhonePid = phone.PhonePid;
        if (itunes?.ITunesPid != null) t.ITunesPid = itunes.ITunesPid;
        else if (phone?.ITunesPid != null && t.ITunesPid is null) t.ITunesPid = phone.ITunesPid;
    }

    /// <summary>
    /// Live iTunes gives a song's length in whole seconds, rounded down; the phone and iTunes' XML give milliseconds. When
    /// <paramref name="length"/> is such a rounded one, this is the exact length it stands for: the phone's, else the one
    /// already known. Without it, minutes would be about half a second per play low, and move with how iTunes was read.
    /// </summary>
    internal static long ExactLength(long length, long phone, long known)
    {
        if (length % 1000 != 0) return length;
        foreach (long exact in (ReadOnlySpan<long>)[phone, known])
            if (exact > length && exact < length + 1000) return exact;
        return length;
    }

    public sealed record PairingPreview(int Total, int ById, int ByName, int PhoneOnly, int ITunesOnly);

    /// <summary>How the phone and iTunes songs would be matched, without saving anything (for dry runs).</summary>
    public static PairingPreview Preview(IReadOnlyList<LibraryTrack> phone, IReadOnlyList<LibraryTrack> itunes)
    {
        var pairs = Pair(phone, itunes, out int byId, out int byName);
        return new PairingPreview(pairs.Count, byId, byName, pairs.Count(p => p.itunes is null), pairs.Count(p => p.phone is null));
    }

    /// <summary>Pairs each phone song with its iTunes copy: by ID first, then by artist/title and closest duration.</summary>
    internal static List<(LibraryTrack? phone, LibraryTrack? itunes)> Pair(
        IReadOnlyList<LibraryTrack> phone, IReadOnlyList<LibraryTrack> itunes, out int byId, out int byName)
    {
        byId = byName = 0;
        var result = new List<(LibraryTrack?, LibraryTrack?)>();
        var itunesById = new Dictionary<string, LibraryTrack>();
        foreach (var t in itunes) if (t.ITunesPid != null) itunesById.TryAdd(t.ITunesPid, t);
        var itunesByName = itunes.ToLookup(t => TrackKey.Loose(t.Artist, t.Title));
        var taken = new HashSet<LibraryTrack>(ReferenceEqualityComparer.Instance);

        var unpaired = new List<LibraryTrack>();
        foreach (var p in phone)
        {
            if (p.ITunesPid != null && itunesById.TryGetValue(p.ITunesPid, out var i) && taken.Add(i))
            {
                result.Add((p, i));
                byId++;
            }
            else unpaired.Add(p);
        }
        foreach (var p in unpaired)
        {
            var match = itunesByName[TrackKey.Loose(p.Artist, p.Title)]
                .Where(i => !taken.Contains(i) && Close(i.DurationMs, p.DurationMs))
                .OrderBy(i => Math.Abs(i.DurationMs - p.DurationMs))
                .FirstOrDefault();
            if (match != null)
            {
                taken.Add(match);
                result.Add((p, match));
                byName++;
            }
            else result.Add((p, null));
        }
        foreach (var i in itunes) if (!taken.Contains(i)) result.Add((null, i));
        return result;
    }

    static bool Close(long a, long b) => a <= 0 || b <= 0 || Math.Abs(a - b) <= DurationToleranceMs;

    /// <summary>The known tracks, indexed for resolving a library song to its Rewound track.</summary>
    sealed class Catalog
    {
        readonly Dictionary<string, TrackRow> _byITunes = new();
        readonly Dictionary<string, TrackRow> _byPhone = new();
        readonly Dictionary<string, List<TrackRow>> _byKey = new();
        readonly Dictionary<string, List<TrackRow>> _byLoose = new();

        public Catalog(IEnumerable<TrackRow> tracks) { foreach (var t in tracks) Add(t); }

        public void Add(TrackRow t)
        {
            if (t.ITunesPid != null) _byITunes[t.ITunesPid] = t;
            if (t.PhonePid != null) _byPhone[t.PhonePid] = t;
            Bucket(_byKey, t.Key).Add(t);
            Bucket(_byLoose, TrackKey.Loose(t.Artist, t.Title)).Add(t);
        }

        public void Reindex(TrackRow t, Action change)
        {
            _byKey.GetValueOrDefault(t.Key)?.Remove(t);
            _byLoose.GetValueOrDefault(TrackKey.Loose(t.Artist, t.Title))?.Remove(t);
            change();
            Add(t);
        }

        public TrackRow? Resolve(LibraryTrack? phone, LibraryTrack? itunes, HashSet<long> used)
        {
            TrackRow? Free(TrackRow? t) => t != null && !used.Contains(t.Id) ? t : null;

            if (itunes?.ITunesPid is { } ip && Free(_byITunes.GetValueOrDefault(ip)) is { } a) return a;
            if (phone?.ITunesPid is { } sp && Free(_byITunes.GetValueOrDefault(sp)) is { } b) return b;
            if (phone?.PhonePid is { } pp && Free(_byPhone.GetValueOrDefault(pp)) is { } c) return c;

            var meta = itunes ?? phone!;
            long ms = meta.DurationMs;
            var key = TrackKey.For(meta.Artist, meta.Title, meta.Album);
            var exact = _byKey.GetValueOrDefault(key)?.Where(t => !used.Contains(t.Id) && Close(t.DurationMs, ms))
                .OrderBy(t => Math.Abs(t.DurationMs - ms)).FirstOrDefault();
            if (exact != null) return exact;
            // Same artist and title on a different album (re-tagged, or a single vs. the album): only when there's one candidate.
            var loose = _byLoose.GetValueOrDefault(TrackKey.Loose(meta.Artist, meta.Title))?
                .Where(t => !used.Contains(t.Id) && Close(t.DurationMs, ms)).ToList();
            return loose is { Count: 1 } ? loose[0] : null;
        }

        static List<TrackRow> Bucket(Dictionary<string, List<TrackRow>> d, string k)
        {
            if (!d.TryGetValue(k, out var list)) d[k] = list = [];
            return list;
        }
    }
}
