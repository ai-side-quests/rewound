using System.Text.Json;
using Rewound.Core.Library;
using Rewound.Core.Storage;
using Rewound.Core.Sync;

namespace Rewound.Core.Playlists;

/// <summary>
/// A song that was in a playlist on the phone until a sync took it out. It was last there in snapshot
/// <see cref="LastIn"/> and gone by <see cref="GoneBy"/>.
/// </summary>
public sealed record DroppedSong(string Playlist, PlaylistSong Song, SnapshotRow LastIn, SnapshotRow GoneBy)
{
    /// <summary>What an Ignore (or a put-back) is remembered by: this loss only, so a later one is found again.</summary>
    public string Id => $"{LastIn.Id}/{Song.TrackId}/{Playlist}";
}

/// <summary>
/// Finds songs iTunes' sync took out of the phone's playlists (SPEC §9). iTunes carries playlist changes made on the
/// phone back at the next sync, but only for songs whose phone copy is linked to the iTunes one. A song bought on the
/// phone isn't linked until its first sync (or later, NOTES §2), so if it was already added to a playlist there, that
/// sync leaves it out of the iTunes playlist and then takes it out of the phone's.
///
/// A song counts as dropped when it was in a phone playlist in one snapshot and gone in the next, wasn't linked at the
/// time, is still on the phone, and iTunes never had it in that playlist. A linked song that goes was taken out by the
/// user, so it's left alone.
/// This class only reads; <see cref="ITunesSongRestorer"/> puts songs back.
/// </summary>
public static class DroppedSongs
{
    const string HandledSetting = "playlists.dropped_handled";

    /// <summary>The songs still missing from their playlist, newest loss first. Ignored and put-back ones are left out.</summary>
    public static List<DroppedSong> Find(RewoundStore store) =>
        Find(store, snapshot => LinkedInPull(store.DataFolder, snapshot));

    /// <param name="linkedPhonePids">For snapshots that didn't record links: the phone IDs that were linked, or null if that can't be told any more.</param>
    internal static List<DroppedSong> Find(RewoundStore store, Func<SnapshotRow, IReadOnlySet<string>?> linkedPhonePids)
    {
        var snapshots = store.Snapshots().Where(s => s.Source != SnapshotSources.Import).ToList();   // oldest first
        var history = store.PlaylistHistory().ToLookup(p => (p.SnapshotId, p.Side));
        var ours = store.RewoundPlaylists().Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var restored = store.ResetEvents().Select(r => r.SnapshotId).OfType<long>().ToHashSet();
        var tracks = store.Tracks().ToDictionary(t => t.Id);
        var handled = Handled(store);

        var last = new Dictionary<(long? Device, string Name), (SnapshotRow Snapshot, IReadOnlyList<long> Ids)>();
        var inITunes = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);      // ever
        var phoneNow = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        var itunesNow = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        var found = new Dictionary<(string Name, long Track), DroppedSong>();              // the latest loss of each

        foreach (var s in snapshots)
        {
            foreach (var p in history[(s.Id, "itunes")])
            {
                itunesNow[p.Name] = p.TrackIds;
                if (!inITunes.TryGetValue(p.Name, out var ever)) inITunes[p.Name] = ever = [];
                ever.UnionWith(p.TrackIds);
            }
            foreach (var p in history[(s.Id, "phone")])
            {
                phoneNow[p.Name] = p.TrackIds;
                var key = (s.DeviceId, p.Name);
                // A restored phone loses songs for other reasons; so does a playlist that's gone altogether (never reached here).
                if (last.TryGetValue(key, out var before) && !ours.Contains(p.Name) && !restored.Contains(s.Id))
                {
                    var known = inITunes.GetValueOrDefault(p.Name);
                    foreach (long id in before.Ids.Except(p.TrackIds))
                        if (known?.Contains(id) != true && tracks.TryGetValue(id, out var t))
                            found[(p.Name, id)] = new DroppedSong(p.Name, new PlaylistSong(id, t.ITunesPid, t.Title, t.DisplayArtist), before.Snapshot, s);
                }
                last[key] = (s, p.TrackIds);
            }
        }

        bool Back(DroppedSong d) => phoneNow.GetValueOrDefault(d.Playlist)?.Contains(d.Song.TrackId) == true
                                    || itunesNow.GetValueOrDefault(d.Playlist)?.Contains(d.Song.TrackId) == true;
        var observed = new Dictionary<long, Dictionary<long, ObservationRow>>();
        ObservationRow? Observed(SnapshotRow s, long track)
        {
            if (!observed.TryGetValue(s.Id, out var rows)) observed[s.Id] = rows = store.Observations(s.Id).ToDictionary(o => o.TrackId);
            return rows.GetValueOrDefault(track);
        }
        // Deleted from the phone altogether: that's why it left the playlist.
        bool StillOnPhone(DroppedSong d) => Observed(d.GoneBy, d.Song.TrackId)?.PhonePlays != null;
        var pulls = new Dictionary<long, IReadOnlySet<string>?>();
        bool WasUnlinked(DroppedSong d)
        {
            if (Observed(d.LastIn, d.Song.TrackId)?.PhoneLinked is { } linked) return !linked;
            // Recorded before Rewound kept this: ask the phone copy the snapshot was taken from, if it's still there.
            if (!pulls.TryGetValue(d.LastIn.Id, out var pull)) pulls[d.LastIn.Id] = pull = linkedPhonePids(d.LastIn);
            return pull != null && tracks[d.Song.TrackId].PhonePid is { } pid && !pull.Contains(pid);
        }

        return [.. found.Values.Where(d => !handled.Contains(d.Id) && !Back(d) && StillOnPhone(d) && WasUnlinked(d))
            .OrderByDescending(d => d.GoneBy.TakenAt).ThenBy(d => d.Playlist, StringComparer.CurrentCulture)
            .ThenBy(d => d.Song.Display, StringComparer.CurrentCulture)];
    }

    static IReadOnlySet<string>? LinkedInPull(string dataFolder, SnapshotRow snapshot)
    {
        if (PlayPushPlanner.PullFor(dataFolder, snapshot.TakenAt) is not { } pull) return null;
        try
        {
            return PhoneLibraryReader.Read(pull, snapshot.TakenAt).Tracks
                .Where(t => t.ITunesPid != null && t.PhonePid != null).Select(t => t.PhonePid!).ToHashSet();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or PhoneSchemaException or Microsoft.Data.Sqlite.SqliteException)
        {
            Diagnostics.AppLog.Error($"Couldn't read the phone copy from snapshot #{snapshot.Id}.", e);
            return null;
        }
    }

    static HashSet<string> Handled(RewoundStore store) =>
        store.GetSetting(HandledSetting) is { Length: > 0 } json ? JsonSerializer.Deserialize<HashSet<string>>(json) ?? [] : [];

    /// <summary>Stops listing these losses: they were put back, or the user doesn't want them back.</summary>
    public static void Handle(RewoundStore store, IEnumerable<DroppedSong> songs)
    {
        var handled = Handled(store);
        handled.UnionWith(songs.Select(s => s.Id));
        store.SetSetting(HandledSetting, JsonSerializer.Serialize(handled.Order(StringComparer.Ordinal)));
    }

    /// <summary>"Christmas", "Christmas and Gym", "Christmas, Gym and 2 more playlists": the playlists the songs are from.</summary>
    public static string PlaylistNames(IEnumerable<DroppedSong> songs)
    {
        var names = songs.Select(s => $"\"{s.Playlist}\"").Distinct().ToList();
        return names.Count switch
        {
            0 => "",
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            3 => $"{names[0]}, {names[1]} and {names[2]}",
            _ => $"{names[0]}, {names[1]} and {names.Count - 2} more playlists",
        };
    }
}
