using Rewound.Core.Counting;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;

namespace Rewound.Core.Sync;

/// <summary>A song whose iTunes play count can be raised to the phone's.</summary>
public sealed record PlayPushItem(long TrackId, string ITunesPid, string Title, string Artist, int ITunesPlays, int PhonePlays,
                                  DateTimeOffset? LastPlayed);

/// <summary>A song the phone has more plays for that is left alone, and why.</summary>
public sealed record PlayPushHeld(string Title, string Artist, int ITunesPlays, int PhonePlays, string Reason);

/// <summary>What a play-count push would do, worked out from one snapshot and the phone copy it was taken from.</summary>
public sealed record PlayPushPlan(SnapshotRow Snapshot, IReadOnlyList<PlayPushItem> Items, IReadOnlyList<PlayPushHeld> Held, int Linked);

/// <summary>
/// Plans the play-count push (SPEC §9): raise iTunes' count to the phone's where iTunes can't do it itself.
///
/// When a phone song is the same item as an iTunes song (its sync ID is the iTunes persistent ID), iTunes adds the
/// phone's new plays at every sync. Raising that song here would make the next sync add them again, and would undo a
/// count the user reset on purpose, so those songs are never pushed. Only songs Rewound paired by name are: the phone's
/// copy isn't linked to the iTunes one (bought on the phone, re-bought, re-added), so iTunes never sees its plays.
///
/// Counts are taken from the latest snapshot that read both sides. A song Rewound didn't fully count (impossible or
/// copied plays) is held back. Nothing is changed here; <see cref="ITunesPlayWriter"/> does the writing.
/// </summary>
public static class PlayPushPlanner
{
    /// <summary>How far apart a snapshot and its phone copy may be.</summary>
    static readonly TimeSpan PullMatch = TimeSpan.FromMinutes(2);

    public static PlayPushPlan Plan(RewoundStore store)
    {
        var snapshots = store.Snapshots().OrderBy(s => s.TakenAt).ThenBy(s => s.Id).ToList();
        var snapshot = snapshots.LastOrDefault(s => s.HasPhone && s.HasITunes && s.Source != SnapshotSources.Import)
            ?? throw new InvalidOperationException("Take a snapshot with your iPhone connected and iTunes readable first.");
        var pull = PullFor(store.DataFolder, snapshot.TakenAt)
            ?? throw new InvalidOperationException(
                $"The copy of your iPhone's library from snapshot #{snapshot.Id} is gone. Take a new snapshot with your iPhone connected.");
        var phone = PhoneLibraryReader.Read(pull, snapshot.TakenAt).Tracks
            .Where(t => t.PhonePid != null).GroupBy(t => t.PhonePid!).ToDictionary(g => g.Key, g => g.First());
        return Plan(store, snapshot, phone);
    }

    /// <summary>The plan for <paramref name="snapshot"/>, with the phone's songs from its copy keyed by phone ID.</summary>
    public static PlayPushPlan Plan(RewoundStore store, SnapshotRow snapshot, IReadOnlyDictionary<string, LibraryTrack> phoneByPid)
    {
        var tracks = store.Tracks().ToDictionary(t => t.Id);
        var snapshots = store.Snapshots();
        var observations = store.Observations();
        var counts = PlayCounter.CountAll(snapshots, observations, tracks.ToDictionary(kv => kv.Key, kv => kv.Value.Owned),
            CountSource.Max, tracks.ToDictionary(kv => kv.Key, kv => kv.Value.DurationMs));

        var items = new List<PlayPushItem>();
        var held = new List<PlayPushHeld>();
        int linked = 0;
        foreach (var o in observations.Where(o => o.SnapshotId == snapshot.Id))
        {
            if (o.PhonePlays is not { } phonePlays || o.ITunesPlays is not { } itunesPlays || phonePlays <= itunesPlays) continue;
            if (!tracks.TryGetValue(o.TrackId, out var t) || t.ITunesPid is null || t.PhonePid is null) continue;
            if (!phoneByPid.TryGetValue(t.PhonePid, out var p)) continue;
            if (string.Equals(p.ITunesPid, t.ITunesPid, StringComparison.OrdinalIgnoreCase)) { linked++; continue; }

            var c = counts.GetValueOrDefault(t.Id);
            if (c is { ImpossiblePlays: > 0 } || c is { CopiedPlays: > 0 })
            {
                held.Add(new PlayPushHeld(t.Title, t.DisplayArtist, itunesPlays, phonePlays,
                    c.ImpossiblePlays > 0
                        ? "Its phone count jumped by more plays than could fit in the time, so Rewound didn't count them."
                        : "Its count went up without being played (plays copied from another copy), so Rewound didn't count them."));
                continue;
            }
            items.Add(new PlayPushItem(t.Id, t.ITunesPid, t.Title, t.DisplayArtist, itunesPlays, phonePlays, o.LastPlayed));
        }
        return new PlayPushPlan(snapshot,
            items.OrderByDescending(i => i.PhonePlays - i.ITunesPlays).ThenBy(i => i.Artist).ThenBy(i => i.Title).ToList(),
            held, linked);
    }

    /// <summary>The saved phone copy a snapshot was taken from (its folder is named for the moment it was copied).</summary>
    public static string? PullFor(string dataFolder, DateTimeOffset takenAt)
    {
        var pulls = new DirectoryInfo(Path.Combine(dataFolder, "pulls"));
        if (!pulls.Exists) return null;
        return pulls.GetDirectories()
            .Where(d => File.Exists(Path.Combine(d.FullName, "MediaLibrary.sqlitedb")))
            .Select(d => (d, at: PhonePuller.FolderTime(d)))
            .Where(x => x.at is { } at && (at - takenAt).Duration() <= PullMatch)
            .OrderBy(x => (x.at!.Value - takenAt).Duration())
            .Select(x => x.d.FullName)
            .FirstOrDefault();
    }
}
