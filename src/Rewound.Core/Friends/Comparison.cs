using System.Text.RegularExpressions;
using Rewound.Core.Text;

namespace Rewound.Core.Friends;

/// <summary>Two people side by side (SPEC §8): taste match, shared artists and songs, who listened more, each #1.</summary>
public sealed record PairComparison(
    string A, string B, int MatchPercent,
    IReadOnlyList<string> SharedArtists, IReadOnlyList<ShareSong> SharedSongs,
    double MinutesA, double MinutesB,
    ShareSong? TopSongA, ShareSong? TopSongB, ShareArtist? TopArtistA, ShareArtist? TopArtistB)
{
    /// <summary>Who listened more, or null when it's within 5%.</summary>
    public string? MoreListening => Math.Abs(MinutesA - MinutesB) <= Math.Max(MinutesA, MinutesB) * 0.05 ? null : MinutesA > MinutesB ? A : B;
}

public sealed record Ranked(string Name, double Value);
public sealed record Match(string A, string B, int Percent);
/// <summary>What the most people have in their top lists: the names of those people, in the order given.</summary>
public sealed record Anthem(string Title, string? Artist, IReadOnlyList<string> People);
public sealed record PersonTop(string Name, ShareSong? Song, ShareArtist? Artist);
public sealed record Unique(string Name, int AverageMatch);

/// <summary>A group of 2 to 10 people (SPEC §8).</summary>
public sealed record GroupComparison(
    IReadOnlyList<Ranked> ByMinutes, IReadOnlyList<Ranked> BySongs, IReadOnlyList<Ranked> ByArtists,
    Anthem? ArtistAnthem, Anthem? SongAnthem,
    Match? BestMatch, IReadOnlyList<Match> Matches, Unique? MostUnique,
    IReadOnlyList<PersonTop> Tops, IReadOnlyList<Anthem> SharedFavorites);

/// <summary>
/// Comparing share files. Songs and artists are matched by normalized names; a collaboration counts for its first
/// artist ("A &amp; B" is A), since Spotify lists only the main artist; "Remastered" suffixes are ignored.
/// Taste match is the cosine similarity of artist play shares (weight 0.7) plus song play shares (0.3).
/// </summary>
public static partial class Comparison
{
    public const int MaxPeople = 10;
    const double ArtistWeight = 0.7, SongWeight = 0.3;

    // ------------------------------------------------------------------ keys

    public static string ArtistKey(string? artist) => TrackKey.Normalize(Collab().Split(artist ?? "")[0]);

    public static string SongKey(string? title, string? artist) =>
        $"{TrackKey.Normalize(Remaster().Replace(title ?? "", ""))}|{ArtistKey(artist)}";

    static Dictionary<string, double> Shares<T>(IEnumerable<T> items, Func<T, string> key, Func<T, double> plays)
    {
        var sums = new Dictionary<string, double>();
        foreach (var i in items)
        {
            string k = key(i);
            if (k.Length == 0 || k == "|") continue;
            sums[k] = sums.GetValueOrDefault(k) + Math.Max(0, plays(i));
        }
        double total = sums.Values.Sum();
        return total <= 0 ? [] : sums.ToDictionary(kv => kv.Key, kv => kv.Value / total);
    }

    static Dictionary<string, double> ArtistShares(ShareFile f) => Shares(f.TopArtists, a => ArtistKey(a.Name), a => a.Plays);
    static Dictionary<string, double> SongShares(ShareFile f) => Shares(f.TopSongs, s => SongKey(s.Title, s.Artist), s => s.Plays);

    static double Cosine(Dictionary<string, double> a, Dictionary<string, double> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        double dot = a.Sum(kv => kv.Value * b.GetValueOrDefault(kv.Key));
        double na = Math.Sqrt(a.Values.Sum(v => v * v)), nb = Math.Sqrt(b.Values.Sum(v => v * v));
        return na == 0 || nb == 0 ? 0 : dot / (na * nb);
    }

    /// <summary>Taste match, 0 to 100.</summary>
    public static int MatchPercent(ShareFile a, ShareFile b) =>
        (int)Math.Round(100 * (ArtistWeight * Cosine(ArtistShares(a), ArtistShares(b)) + SongWeight * Cosine(SongShares(a), SongShares(b))));

    // ------------------------------------------------------------------ two people

    public static PairComparison Pair(ShareFile a, ShareFile b)
    {
        var aArtists = ArtistShares(a);
        var bArtists = ArtistShares(b);
        var sharedArtists = a.TopArtists
            .GroupBy(x => ArtistKey(x.Name)).Where(g => bArtists.ContainsKey(g.Key))
            .OrderByDescending(g => aArtists[g.Key] + bArtists[g.Key])
            .Select(g => g.First().Name).ToList();
        var bSongs = SongShares(b);
        var aSongs = SongShares(a);
        var sharedSongs = a.TopSongs
            .GroupBy(s => SongKey(s.Title, s.Artist)).Where(g => bSongs.ContainsKey(g.Key))
            .OrderByDescending(g => aSongs[g.Key] + bSongs[g.Key])
            .Select(g => g.First()).ToList();
        return new PairComparison(a.Name, b.Name, MatchPercent(a, b), sharedArtists, sharedSongs,
            a.Totals.Minutes, b.Totals.Minutes, a.TopSongs.FirstOrDefault(), b.TopSongs.FirstOrDefault(),
            a.TopArtists.FirstOrDefault(), b.TopArtists.FirstOrDefault());
    }

    // ------------------------------------------------------------------ a group

    public static GroupComparison Group(IReadOnlyList<ShareFile> people)
    {
        if (people.Count < 2) throw new ArgumentException("Comparing needs at least two people.");
        if (people.Count > MaxPeople) throw new ArgumentException($"Rewound compares up to {MaxPeople} people at a time.");
        people = Distinct(people);

        List<Ranked> By(Func<ShareFile, double> value) =>
            [.. people.Select(p => new Ranked(p.Name, value(p))).OrderByDescending(r => r.Value).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];

        var matches = new List<Match>();
        for (int i = 0; i < people.Count; i++)
            for (int j = i + 1; j < people.Count; j++)
                matches.Add(new Match(people[i].Name, people[j].Name, MatchPercent(people[i], people[j])));
        var best = matches.OrderByDescending(m => m.Percent).FirstOrDefault();

        Unique? unique = null;
        if (people.Count >= 3)
        {
            var averages = people.Select(p => new Unique(p.Name,
                (int)Math.Round(matches.Where(m => m.A == p.Name || m.B == p.Name).Average(m => m.Percent)))).ToList();
            unique = averages.OrderBy(u => u.AverageMatch).ThenBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).First();
        }

        // Artists and songs by how many people have them, then by their combined share.
        var artistShares = people.Select(ArtistShares).ToList();
        var artists = Gather(people, p => p.TopArtists, a => ArtistKey(a.Name), a => a.Name, _ => null, artistShares);
        var songShares = people.Select(SongShares).ToList();
        var songs = Gather(people, p => p.TopSongs, s => SongKey(s.Title, s.Artist), s => s.Title, s => s.Artist, songShares);

        int half = (int)Math.Ceiling(people.Count / 2.0);
        return new GroupComparison(
            By(p => p.Totals.Minutes), By(p => p.Totals.Songs), By(p => p.Totals.Artists),
            artists.FirstOrDefault(a => a.People.Count >= 2), songs.FirstOrDefault(s => s.People.Count >= 2),
            best, matches, unique,
            [.. people.Select(p => new PersonTop(p.Name, p.TopSongs.FirstOrDefault(), p.TopArtists.FirstOrDefault()))],
            [.. artists.Where(a => a.People.Count >= Math.Max(2, half))]);
    }

    /// <summary>The same people, with a number after a name that's already taken ("Alex", "Alex (2)").</summary>
    public static IReadOnlyList<ShareFile> Distinct(IReadOnlyList<ShareFile> people)
    {
        var taken = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var result = new List<ShareFile>();
        foreach (var p in people)
        {
            string name = p.Name;
            for (int n = 2; !taken.Add(name); n++) name = $"{p.Name} ({n})";
            result.Add(name == p.Name ? p : p.WithName(name));
        }
        return result;
    }

    static List<Anthem> Gather<T>(IReadOnlyList<ShareFile> people, Func<ShareFile, IEnumerable<T>> items, Func<T, string> key,
        Func<T, string> title, Func<T, string?> artist, List<Dictionary<string, double>> shares)
    {
        var seen = new Dictionary<string, (T First, List<int> Who)>();
        for (int i = 0; i < people.Count; i++)
            foreach (var item in items(people[i]))
            {
                string k = key(item);
                if (k.Length == 0 || k == "|") continue;
                if (!seen.TryGetValue(k, out var entry)) seen[k] = entry = (item, []);
                if (!entry.Who.Contains(i)) entry.Who.Add(i);
            }
        return [.. seen
            .OrderByDescending(kv => kv.Value.Who.Count)
            .ThenByDescending(kv => kv.Value.Who.Sum(i => shares[i].GetValueOrDefault(kv.Key)))
            .Select(kv => new Anthem(title(kv.Value.First), artist(kv.Value.First), [.. kv.Value.Who.Order().Select(i => people[i].Name)]))];
    }

    [GeneratedRegex(@"\s+(?:&|x|×|/)\s+|\s*[,;]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Collab();

    [GeneratedRegex(@"\s*(?:[-–]\s*[^-–]*remaster[^-–]*|[\(\[][^\)\]]*remaster[^\)\]]*[\)\]])\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Remaster();
}
