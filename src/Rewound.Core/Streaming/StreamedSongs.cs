using Rewound.Core.Friends;
using Rewound.Core.Storage;
using Rewound.Core.Text;
using Rewound.Core.Wrapped;

namespace Rewound.Core.Streaming;

/// <summary>
/// Finds the library song each streamed one is, so their plays add up (SPEC §6): by artist and title, then more
/// loosely (first-listed artist, no "Remastered"). A song the library doesn't have becomes a stand-in track with a
/// negative ID, with the genre the library gives its artist. Left-out songs and artists are left out here too.
/// </summary>
/// <param name="weight">Which of a song's copies in the library gets the plays: the one with the most.</param>
internal sealed class StreamedSongs(IReadOnlyDictionary<long, TrackRow> tracks, Exclusions exclusions, Func<TrackRow, double> weight)
{
    readonly ILookup<string, TrackRow> _exact = tracks.Values.ToLookup(t => TrackKey.Loose(t.Artist, t.Title));
    readonly ILookup<string, TrackRow> _loose = tracks.Values.ToLookup(t => Comparison.SongKey(t.Title, t.Artist));
    readonly Dictionary<string, string> _genres = tracks.Values.Where(t => t.Genre.Trim().Length > 0)
        .GroupBy(t => Comparison.ArtistKey(t.Artist))
        .ToDictionary(g => g.Key, g => g.GroupBy(t => t.Genre.Trim()).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key);
    readonly Dictionary<(string Title, string Artist), TrackRow?> _found = [];
    readonly Dictionary<string, TrackRow> _streamedOnly = [];

    /// <summary>The song's track, or null if it's left out of the stats.</summary>
    public TrackRow? Track(string title, string artist, string? album)
    {
        if (!_found.TryGetValue((title, artist), out var track)) _found[(title, artist)] = track = Find(title, artist);
        // The same song from a single and an album is one song; the first album named is the one shown.
        if (track is { Id: < 0, Album: "" } && !string.IsNullOrWhiteSpace(album)) track.Album = album;
        return track;
    }

    TrackRow? Find(string title, string artist)
    {
        string exact = TrackKey.Loose(artist, title), loose = Comparison.SongKey(title, artist);
        // A title or artist in no letters or digits at all has an empty key: that matches nothing.
        var copies = exact.StartsWith('|') || exact.EndsWith('|') ? [] : _exact[exact].ToList();
        if (copies.Count == 0 && !loose.StartsWith('|') && !loose.EndsWith('|')) copies = [.. _loose[loose]];
        if (copies.Count > 0)
            return copies.Any(t => exclusions.IsExcluded(t.Id)) ? null : copies.OrderByDescending(weight).ThenBy(t => t.Id).First();
        if (exclusions.IsArtistExcluded(artist)) return null;

        string key = exact == "|" ? $"{artist}|{title}" : exact;
        if (!_streamedOnly.TryGetValue(key, out var track))
            _streamedOnly[key] = track = new TrackRow
            {
                Id = -1 - _streamedOnly.Count, Key = $"{key}|", Title = title, Artist = artist,
                Genre = _genres.GetValueOrDefault(Comparison.ArtistKey(artist)) ?? "",
            };
        return track;
    }
}
