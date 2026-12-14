using Rewound.Core.Storage;
using Rewound.Core.Text;

namespace Rewound.Core.Wrapped;

/// <summary>An exclusion, or something that could be excluded: what's stored, how it reads, and how many songs it covers.</summary>
public sealed record ExclusionItem(string Kind, string Value, string Display, string Detail, int Songs);

/// <summary>
/// Settings → Exclusions (SPEC §11): the exclusions as they read, and the playlists, artists and songs that could be
/// excluded, found by a few typed letters. Songs are stored by track key, artists by name, playlists by name
/// (matched against the latest membership seen on either side, as <see cref="Exclusions"/> does).
/// </summary>
public sealed class ExclusionCatalog
{
    /// <summary>Rewound's own playlists are made from the stats, so excluding one would make no sense.</summary>
    const string RewoundPrefix = "Rewound · ";

    readonly List<TrackRow> _tracks;
    readonly Dictionary<string, TrackRow> _byKey;
    readonly List<(string Name, int Songs)> _playlists;
    readonly List<(string Name, int Songs)> _artists;
    readonly HashSet<(string Kind, string Value)> _excluded;

    ExclusionCatalog(RewoundStore store)
    {
        _tracks = store.Tracks();
        _byKey = _tracks.GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First());
        _playlists = store.LatestPlaylists()
            .Where(p => !p.Name.StartsWith(RewoundPrefix, StringComparison.Ordinal))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Name, g.Max(p => p.TrackIds.Count)))
            .OrderBy(p => p.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
        _artists = _tracks.GroupBy(t => TrackKey.Normalize(t.DisplayArtist))
            .Select(g => (g.GroupBy(t => t.DisplayArtist).OrderByDescending(x => x.Count()).First().Key, g.Count()))
            .OrderBy(a => a.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
        var rows = store.Exclusions();
        _excluded = rows.Select(r => (r.Kind, Norm(r.Kind, r.Value))).ToHashSet();
        Current = rows.Select(r => Describe(r.Kind, r.Value)).ToList();
    }

    public static ExclusionCatalog Load(RewoundStore store) => new(store);

    /// <summary>What's excluded now, as stored, in kind then name order.</summary>
    public IReadOnlyList<ExclusionItem> Current { get; }

    static string Norm(string kind, string value) => kind == ExclusionKinds.Artist ? TrackKey.Normalize(value) : value.Trim().ToLowerInvariant();

    ExclusionItem Describe(string kind, string value)
    {
        switch (kind)
        {
            case ExclusionKinds.Playlist:
                var pl = _playlists.FirstOrDefault(p => string.Equals(p.Name, value.Trim(), StringComparison.OrdinalIgnoreCase));
                return new(kind, value, value, pl.Name is null ? "Not seen in a snapshot yet" : Plural(pl.Songs, "song"), pl.Songs);
            case ExclusionKinds.Artist:
                int songs = _tracks.Count(t => TrackKey.Normalize(t.Artist) == TrackKey.Normalize(value)
                                               || TrackKey.Normalize(t.AlbumArtist) == TrackKey.Normalize(value));
                return new(kind, value, value, Plural(songs, "song"), songs);
            default:
                var t = _byKey.GetValueOrDefault(value.Trim())
                        ?? (value.StartsWith("id:") && long.TryParse(value[3..], out var id) ? _tracks.FirstOrDefault(x => x.Id == id) : null);
                return t is null
                    ? new(kind, value, value, "Not in your library", 0)
                    : new(kind, value, SongName(t), t.Album, 1);
        }
    }

    /// <summary>Up to <paramref name="limit"/> playlists, artists or songs matching <paramref name="text"/> that aren't excluded yet.</summary>
    public IReadOnlyList<ExclusionItem> Search(string kind, string text, int limit = 8)
    {
        text = text.Trim();
        if (text.Length == 0) return [];
        bool Has(string s) => s.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        bool Starts(string s) => s.StartsWith(text, StringComparison.CurrentCultureIgnoreCase);
        bool Free(string value) => !_excluded.Contains((kind, Norm(kind, value)));

        return kind switch
        {
            ExclusionKinds.Playlist => _playlists.Where(p => Has(p.Name) && Free(p.Name))
                .OrderByDescending(p => Starts(p.Name)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Take(limit)
                .Select(p => new ExclusionItem(kind, p.Name, p.Name, Plural(p.Songs, "song"), p.Songs)).ToList(),
            ExclusionKinds.Artist => _artists.Where(a => Has(a.Name) && Free(a.Name))
                .OrderByDescending(a => Starts(a.Name)).ThenByDescending(a => a.Songs).Take(limit)
                .Select(a => new ExclusionItem(kind, a.Name, a.Name, Plural(a.Songs, "song"), a.Songs)).ToList(),
            _ => _tracks.Where(t => (Has(t.Title) || Has(t.DisplayArtist)) && Free(t.Key))
                .GroupBy(t => t.Key).Select(g => g.First())
                .OrderByDescending(t => Starts(t.Title)).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).Take(limit)
                .Select(t => new ExclusionItem(kind, t.Key, SongName(t), t.Album, 1)).ToList(),
        };
    }

    static string SongName(TrackRow t) => $"{t.DisplayArtist} – {t.Title}";
    static string Plural(int n, string noun) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";
}
