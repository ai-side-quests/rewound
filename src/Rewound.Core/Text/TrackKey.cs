using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rewound.Core.Text;

/// <summary>
/// Normalized text keys for matching the same song across the phone, iTunes and imports
/// when no exact ID links them (SPEC §4: lowercase, accents stripped, "feat." removed, punctuation collapsed).
/// </summary>
public static partial class TrackKey
{
    /// <summary>The track's identity key: <c>artist|title|album</c>, normalized.</summary>
    public static string For(string? artist, string? title, string? album)
    {
        var (a, t) = Repair(artist, title);
        return $"{Normalize(a)}|{Normalize(t)}|{Normalize(album)}";
    }

    /// <summary>A looser key, <c>artist|title</c>, for matching when albums differ between copies.</summary>
    public static string Loose(string? artist, string? title)
    {
        var (a, t) = Repair(artist, title);
        return $"{Normalize(a)}|{Normalize(t)}";
    }

    /// <summary>Lowercase, accents removed, "feat." parts removed, anything that isn't a letter or digit collapsed to one space.</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Feat().Replace(s, " ");
        var decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool space = false;
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                if (space && sb.Length > 0) sb.Append(' ');
                sb.Append(char.ToLowerInvariant(ch));
                space = false;
            }
            else space = true;
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Fixes common junk metadata before keying: a file extension left on the title, and titles like
    /// <c>" - Artist - Song.MP3"</c> with an empty artist (NOTES §3).
    /// </summary>
    internal static (string artist, string title) Repair(string? artist, string? title)
    {
        artist = (artist ?? "").Trim();
        title = Extension().Replace((title ?? "").Trim(), "");
        if (artist.Length == 0)
        {
            var parts = title.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                             .Where(p => p != "-").ToArray();
            if (parts.Length == 2) return (parts[0], parts[1]);
        }
        return (artist, title);
    }

    // "(feat. X)", "[ft. X]", or a trailing "feat. X" / "featuring X" / "ft. X".
    [GeneratedRegex(@"[\(\[]\s*(feat\.?|ft\.?|featuring)\s[^\)\]]*[\)\]]|\s(feat\.?|ft\.|featuring)\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Feat();

    [GeneratedRegex(@"\.(mp3|m4a|aac|wav|flac|aiff?)$", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();
}
