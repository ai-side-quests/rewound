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
    HashSet<string> _artists = [];

    public IReadOnlyCollection<long> TrackIds => _tracks;

    /// <summary>What's left out, as it reads in a sentence: "the Christmas playlist", "Some Band", "“Some Song”".</summary>
    public IReadOnlyList<string> Names { get; private init; } = [];

    public bool IsExcluded(long trackId) => _tracks.Contains(trackId);

    /// <summary>For songs that aren't in the library (streamed ones), which have no track ID to look up.</summary>
    public bool IsArtistExcluded(string artist) => _artists.Contains(TrackKey.Normalize(artist));

    public static Exclusions Resolve(RewoundStore store, IReadOnlyDictionary<long, TrackRow> tracks)
    {
        var rows = store.Exclusions();
        if (rows.Count == 0) return new Exclusions();
        var byKey = tracks.Values.GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var result = new Exclusions { Names = rows.Select(r => Name(r, tracks, byKey)).ToList() };

        var artists = rows.Where(r => r.Kind == ExclusionKinds.Artist).Select(r => TrackKey.Normalize(r.Value)).ToHashSet();
        var keys = rows.Where(r => r.Kind == ExclusionKinds.Track).Select(r => r.Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var playlistNames = rows.Where(r => r.Kind == ExclusionKinds.Playlist).Select(r => r.Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        result._artists = artists;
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

    static string Name(ExclusionRow r, IReadOnlyDictionary<long, TrackRow> tracks, Dictionary<string, TrackRow> byKey)
    {
        string v = r.Value.Trim();
        switch (r.Kind)
        {
            case ExclusionKinds.Playlist: return $"the {v} playlist";
            case ExclusionKinds.Artist:
                // Stored as typed; show the library's spelling when there is one.
                var n = TrackKey.Normalize(v);
                return tracks.Values.FirstOrDefault(t => TrackKey.Normalize(t.Artist) == n)?.Artist
                       ?? tracks.Values.FirstOrDefault(t => TrackKey.Normalize(t.AlbumArtist) == n)?.AlbumArtist ?? v;
            default:
                var t = byKey.GetValueOrDefault(v)
                        ?? (v.StartsWith("id:") && long.TryParse(v[3..], out var id) ? tracks.GetValueOrDefault(id) : null);
                return t is null ? "a song no longer in your library" : $"“{t.Title}”";
        }
    }
}
