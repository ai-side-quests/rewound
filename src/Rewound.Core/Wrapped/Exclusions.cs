using Rewound.Core.Storage;
using Rewound.Core.Text;

namespace Rewound.Core.Wrapped;

/// <summary>
/// Settings → Exclusions (SPEC §6): whole playlists, artists or single songs left out of every stat and share file.
/// Artists are matched by normalized name; songs by track key (or <c>id:N</c>); playlists by name, using the most
/// recent membership seen on either side.
/// </summary>
public sealed class Exclusions
{
    readonly HashSet<long> _tracks = [];

    public IReadOnlyCollection<long> TrackIds => _tracks;

    public bool IsExcluded(long trackId) => _tracks.Contains(trackId);

    public static Exclusions Resolve(RewoundStore store, IReadOnlyDictionary<long, TrackRow> tracks)
    {
        var rows = store.Exclusions();
        var result = new Exclusions();
        if (rows.Count == 0) return result;

        var artists = rows.Where(r => r.Kind == ExclusionKinds.Artist).Select(r => TrackKey.Normalize(r.Value)).ToHashSet();
        var keys = rows.Where(r => r.Kind == ExclusionKinds.Track).Select(r => r.Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var playlistNames = rows.Where(r => r.Kind == ExclusionKinds.Playlist).Select(r => r.Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var t in tracks.Values)
        {
            if (artists.Contains(TrackKey.Normalize(t.Artist)) || artists.Contains(TrackKey.Normalize(t.AlbumArtist))
                || keys.Contains(t.Key) || keys.Contains($"id:{t.Id}"))
                result._tracks.Add(t.Id);
        }
        if (playlistNames.Count > 0)
            foreach (var p in store.LatestPlaylists().Where(p => playlistNames.Contains(p.Name)))
                foreach (var id in p.TrackIds) result._tracks.Add(id);
        return result;
    }
}
