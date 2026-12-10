using System.Text.RegularExpressions;
using Rewound.Core.Library;
using Rewound.Core.Text;

namespace Rewound.Core.Health;

/// <summary>
/// The library health scan (SPEC §10): reads what iTunes and the phone report and opens MP3 files to check them.
/// Read only: it changes nothing anywhere. Fixes are separate, each with a preview first.
/// </summary>
public static partial class HealthScanner
{
    public static HealthReport Scan(LibraryRead? itunes, LibraryRead? phone, string? itunesSource = null,
                                    Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        var issues = new List<HealthIssue>();
        var itunesTracks = itunes?.Tracks ?? [];
        var phoneTracks = phone?.Tracks ?? [];

        // The phone's count is often the higher one; show the larger so the most-played problems stand out.
        var phonePlays = phoneTracks.Where(t => t.ITunesPid != null)
            .GroupBy(t => t.ITunesPid!).ToDictionary(g => g.Key, g => g.Max(t => t.Plays));
        int Plays(LibraryTrack t) => Math.Max(t.Plays, t.ITunesPid != null ? phonePlays.GetValueOrDefault(t.ITunesPid) : 0);

        int mp3s = 0, done = 0;
        foreach (var t in itunesTracks)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(done++, itunesTracks.Count);
            if (FileIssue(t, ref mp3s) is { } issue) issues.Add(issue with { Plays = Plays(t) });
        }
        progress?.Invoke(itunesTracks.Count, itunesTracks.Count);

        // Details come from iTunes, where they're edited; the phone's are a copy of them. With no iTunes, use the phone's.
        foreach (var t in itunesTracks.Count > 0 ? itunesTracks : phoneTracks)
            if (DetailsIssue(t) is { } issue) issues.Add(issue with { Plays = Plays(t) });

        var inITunes = itunesTracks.Select(t => t.ITunesPid).OfType<string>().ToHashSet();
        var inITunesByName = itunesTracks.Where(t => t.HasLocalFile == true).Select(t => TrackKey.Loose(t.Artist, t.Title)).ToHashSet();
        foreach (var t in phoneTracks.Where(t => t.HasLocalFile == false))
        {
            bool copy = itunes != null && ((t.ITunesPid != null && inITunes.Contains(t.ITunesPid)) || inITunesByName.Contains(TrackKey.Loose(t.Artist, t.Title)));
            issues.Add(Issue(HealthIssueKind.PhoneCantPlay, t) with
            {
                Plays = t.Plays,
                Detail = copy
                    ? "The phone has no file for this song, but iTunes has it, so the next sync should put it back."
                    : "The phone has no file for this song" + (itunes != null ? ", and iTunes doesn't have it. " : ". ") +
                      "If playing it says it's not available in your country or region, it was removed from the store: search the store for another version.",
            });
        }

        return new HealthReport
        {
            ScannedAt = DateTimeOffset.Now,
            ITunesSource = itunesSource,
            ITunesSongs = itunesTracks.Count,
            PhonePulledAt = phone?.ReadAt,
            PhoneSongs = phoneTracks.Count,
            Mp3sChecked = mp3s,
            Issues = issues.OrderBy(i => i.Kind).ThenByDescending(i => i.Plays)
                .ThenBy(i => i.Artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
        };
    }

    static HealthIssue? FileIssue(LibraryTrack t, ref int mp3s)
    {
        if (t.IsCloudOnly == true)
            return Issue(HealthIssueKind.CloudOnly, t) with
            {
                Detail = "A purchase that isn't downloaded. In iTunes, find it and click its download button.",
            };
        if (t.Location is null)
            return Issue(HealthIssueKind.MissingFile, t) with
            {
                Detail = t.IsCloudOnly is null
                    ? "iTunes has no file for this song. If it's a purchase, download it in iTunes; otherwise its file needs finding."
                    : "iTunes has no file location for this song.",
            };
        if (!File.Exists(t.Location))
            return Issue(HealthIssueKind.MissingFile, t) with { Path = t.Location, Detail = "Its file is gone from where iTunes expects it." };
        if (!t.Location.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) return null;

        Mp3Inspection m;
        try { m = Mp3Inspector.Inspect(t.Location); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        mp3s++;
        if (!m.IsDamaged) return null;
        return Issue(HealthIssueKind.DamagedMp3, t) with
        {
            Path = t.Location,
            JunkBytes = m.JunkBytes,
            Detail = $"{m.JunkBytes:N0} bytes of junk sit before the audio. They read as {m.JunkFormat} but the song is " +
                     $"{m.StreamFormat}, so players may say the file is damaged.",
        };
    }

    static HealthIssue? DetailsIssue(LibraryTrack t)
    {
        var problems = new List<string>();
        if (t.Artist.Length == 0) problems.Add("no artist");
        else if (WebAddress().IsMatch(t.Artist)) problems.Add("the artist is a web address");
        if (t.Genre.Length == 0) problems.Add("no genre");
        if (FileName().IsMatch(t.Title)) problems.Add("the title looks like a file name");
        if (problems.Count == 0) return null;
        string text = string.Join(", ", problems);
        return Issue(HealthIssueKind.MissingDetails, t) with { Detail = char.ToUpperInvariant(text[0]) + text[1..] + "." };
    }

    static HealthIssue Issue(HealthIssueKind kind, LibraryTrack t) => new()
    {
        Kind = kind,
        Title = t.Title,
        Artist = t.Artist,
        Album = t.Album,
        ITunesPid = t.ITunesPid,
        PhonePid = t.PhonePid,
    };

    [GeneratedRegex(@"\.(mp3|m4a|m4p|aac|wav|wma|flac|aiff?|ogg)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    [GeneratedRegex(@"^\s*(https?://|www\.)|\.(com|net|org|ru|info)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
