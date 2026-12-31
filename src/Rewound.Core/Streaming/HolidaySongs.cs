using Rewound.Core.Text;

namespace Rewound.Core.Streaming;

/// <summary>
/// Finds holiday songs among streamed ones by their titles (SPEC §6), since a download doesn't say what they are.
/// Clear titles count all year; ones that are also ordinary songs ("Thriller", "Joy to the World") only in their season.
/// It goes by words, so it can miss a song or catch a wrong one.
/// </summary>
public sealed class HolidaySongs
{
    enum Kind { None, AllYear, Christmas, Halloween }

    // Words and phrases as TrackKey.Normalize writes them: lowercase, no accents, an apostrophe is a space.
    static readonly string[] AllYear =
    [
        "christmas", "christmastime", "xmas", "x mas", "navidad", "mistletoe", "reindeer", "frosty the snowman", "run rudolph run",
        "let it snow", "winter wonderland", "sleigh ride", "sleigh bells", "silent night", "stille nacht", "o holy night", "oh holy night",
        "deck the hall", "deck the halls", "jingle bell", "jingle bells", "silver bells", "carol of the bells",
        "little drummer boy", "do you hear what i hear", "first noel", "o come all ye faithful", "adeste fideles", "away in a manger",
        "hark the herald angels", "mary did you know", "most wonderful time of the year", "holly jolly", "up on the house top", "up on the housetop",
        "mr grinch", "the grinch", "little saint nick", "marshmallow world", "candy cane lane", "god rest ye merry", "god rest you merry",
        "we three kings", "good king wenceslas", "o little town of bethlehem", "what child is this", "it came upon a midnight clear",
        "o tannenbaum", "in excelsis deo", "caroling caroling", "burrito de belen", "mele kalikimaka", "we wish you the merriest",
        "happy holiday", "happy holidays", "home for the holidays", "this holiday", "auld lang syne", "happy new year",
        "hanukkah", "chanukah", "dreidel", "kwanzaa", "thanksgiving", "peter cottontail",
        "halloween", "monster mash", "spooky scary skeletons", "trick or treat", "purple people eater",
    ];
    static readonly string[] ChristmasSeason =
    [
        "joy to the world", "snowman", "noel", "ho ho ho", "holidays", "underneath the tree", "stop the cavalry", "jingle jangle", "new year s eve",
        "baby it s cold outside", "i ve got my love to keep me warm", "candy canes", "candycanes",
    ];
    static readonly string[] HalloweenSeason =
    [
        "thriller", "ghostbusters", "time warp", "somebody s watching me", "i put a spell on you", "werewolves of london", "spooky",
        "addams family", "dead man s party", "nightmare on my street",
    ];
    /// <summary>In an album's name these are clear enough; the rest of the words above aren't.</summary>
    static readonly string[] Albums = ["christmas", "christmastime", "xmas", "navidad", "halloween", "hanukkah", "chanukah"];
    /// <summary>"Santa" is Santa Claus unless it's a place or a saint.</summary>
    static readonly HashSet<string> NotClaus = ["monica", "fe", "cruz", "ana", "barbara", "maria", "clara", "clarita", "rosa", "lucia", "muerte", "cecilia", "catalina"];

    readonly Dictionary<(string Title, string? Album), Kind> _known = [];

    public bool Is(StreamedPlay play)
    {
        if (!_known.TryGetValue((play.Title, play.Album), out var kind)) _known[(play.Title, play.Album)] = kind = Find(play.Title, play.Album);
        return kind switch
        {
            Kind.AllYear => true,
            Kind.Christmas => play.At.Month is 11 or 12 || play.At is { Month: 1, Day: <= 6 },
            Kind.Halloween => play.At.Month == 10 || play.At is { Month: 11, Day: <= 2 },
            _ => false,
        };
    }

    static Kind Find(string title, string? album)
    {
        string t = $" {TrackKey.Normalize(title)} ", a = $" {TrackKey.Normalize(album)} ";
        bool Has(string text, string[] words) => words.Any(w => text.Contains($" {w} ", StringComparison.Ordinal));
        return Has(t, AllYear) || Has(a, Albums) || IsClaus(t) ? Kind.AllYear
            : Has(t, ChristmasSeason) ? Kind.Christmas
            : Has(t, HalloweenSeason) ? Kind.Halloween
            : Kind.None;
    }

    static bool IsClaus(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.IndexOf(words, "santa");
        return at >= 0 && !(at + 1 < words.Length && NotClaus.Contains(words[at + 1]));
    }
}
