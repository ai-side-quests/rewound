using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rewound.Core.Wrapped;

namespace Rewound.Core.Friends;

/// <summary>
/// A share file (SPEC §8): one person's year in highlights, to compare with friends. <c>Name 2026.rewound</c>, JSON,
/// schema-versioned. Highlights only: names of songs, artists, albums and genres with their plays, the year's totals
/// and minutes by month. No library, no file paths, no device IDs. Spotify imports become the same shape.
/// </summary>
public sealed class ShareFile
{
    public const string FormatName = "rewound-share";
    public const int CurrentSchema = 1;
    public const string Extension = ".rewound";
    public const int MaxItems = 50;
    const long MaxBytes = 2 * 1024 * 1024;
    const int MaxText = 200;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 16,
    };

    public string Format { get; init; } = FormatName;
    public int Schema { get; init; } = CurrentSchema;
    public string Name { get; init; } = "";
    public int Year { get; init; }

    /// <summary>Where it came from: "rewound", or "spotify" (a Spotify data download).</summary>
    public string Source { get; init; } = ShareSources.Rewound;

    /// <summary>Something to keep in mind when comparing, such as a first Rewound year that counts only new songs.</summary>
    public string? Note { get; init; }
    public string AppVersion { get; init; } = "";
    public DateTimeOffset MadeAt { get; init; }

    /// <summary>The days covered: Jan 1 (or the first play) to the last snapshot or play.</summary>
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }

    public ShareTotals Totals { get; init; } = new(0, 0, 0, 0);
    public List<ShareSong> TopSongs { get; init; } = [];
    public List<ShareArtist> TopArtists { get; init; } = [];
    public List<ShareAlbum> TopAlbums { get; init; } = [];
    public List<ShareGenre> TopGenres { get; init; } = [];

    /// <summary>Minutes in each month, January first (12 numbers).</summary>
    public List<double> MonthlyMinutes { get; init; } = [];

    // ------------------------------------------------------------------ making one

    /// <summary>The share file of a Rewind: its top 50s, totals and months. Exclusions are already left out of the report.</summary>
    public static ShareFile FromReport(WrappedReport r, string name, string appVersion) => new()
    {
        Name = CleanName(name),
        Year = r.Year,
        Source = ShareSources.Rewound,
        Note = r.TopListsFrom switch
        {
            "exact" => $"Rewound's first year: the top lists count only songs added in {r.Year}" +
                       (r.Streaming.Count > 0 ? $", and {WrappedBuilder.Join(r.Streaming.Select(s => s.Service).ToList())}." : "."),
            "allTime" => "Rewound's first year: the top lists are by all-time plays.",
            _ => null,
        },
        AppVersion = appVersion,
        MadeAt = DateTimeOffset.Now,
        From = DateOnly.FromDateTime(r.Period.From.LocalDateTime),
        To = DateOnly.FromDateTime(r.Period.To.LocalDateTime),
        Totals = new ShareTotals(Math.Round(r.Totals.Minutes, 1), r.Totals.Plays, r.Totals.Songs, r.Totals.Artists),
        TopSongs = [.. r.TopSongs.Take(MaxItems).Select(s => new ShareSong(s.Title, s.Subtitle, s.Plays, s.Minutes))],
        TopArtists = [.. r.TopArtists.Take(MaxItems).Select(a => new ShareArtist(a.Title, a.Plays, a.Minutes))],
        TopAlbums = [.. r.TopAlbums.Take(MaxItems).Select(a => new ShareAlbum(a.Title, a.Subtitle, a.Plays))],
        TopGenres = [.. r.TopGenres.Take(MaxItems).Select(g => new ShareGenre(g.Title, g.Plays))],
        MonthlyMinutes = [.. Enumerable.Range(1, 12).Select(m => Math.Round(r.ByMonth.FirstOrDefault(x => x.Month == m)?.Minutes ?? 0, 1))],
    };

    /// <summary>The usual file name: "Name 2026.rewound", with characters Windows doesn't allow taken out.</summary>
    public string FileName()
    {
        var bad = Path.GetInvalidFileNameChars();
        string name = new([.. Name.Where(c => !bad.Contains(c))]);
        return $"{(name.Trim().Length > 0 ? name.Trim() : "Rewound")} {Year}{Extension}";
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, ToJson(), new UTF8Encoding(false));
    }

    // ------------------------------------------------------------------ reading one

    /// <summary>Reads a share file someone sent. Anything that isn't one, or is too big, is refused; text is trimmed to size.</summary>
    public static ShareFile Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("There's no such file.", path);
        if (info.Length > MaxBytes) throw new InvalidDataException("That file is too big to be a Rewound share file.");
        return Parse(File.ReadAllText(path));
    }

    public static ShareFile Parse(string json)
    {
        ShareFile? f;
        try { f = JsonSerializer.Deserialize<ShareFile>(json, Json); }
        catch (JsonException) { throw new InvalidDataException("That isn't a Rewound share file."); }
        if (f is null || f.Format != FormatName) throw new InvalidDataException("That isn't a Rewound share file.");
        if (f.Schema > CurrentSchema) throw new InvalidDataException("That share file was made by a newer version of Rewound. Update Rewound to read it.");
        if (f.Year is < 2000 or > 2200) throw new InvalidDataException("That share file has no year in it.");
        if (CleanName(f.Name).Length == 0) throw new InvalidDataException("That share file has no name in it.");
        return f.Cleaned();
    }

    /// <summary>The same file under another name (to tell two people with one name apart).</summary>
    public ShareFile WithName(string name)
    {
        var copy = Cleaned();
        return new ShareFile
        {
            Name = name, Year = copy.Year, Source = copy.Source, Note = copy.Note, AppVersion = copy.AppVersion, MadeAt = copy.MadeAt,
            From = copy.From, To = copy.To, Totals = copy.Totals, TopSongs = copy.TopSongs, TopArtists = copy.TopArtists,
            TopAlbums = copy.TopAlbums, TopGenres = copy.TopGenres, MonthlyMinutes = copy.MonthlyMinutes,
        };
    }

    /// <summary>A copy with every list and text kept to size, and no negative numbers.</summary>
    ShareFile Cleaned() => new()
    {
        Name = CleanName(Name),
        Year = Year,
        Source = Source == ShareSources.Spotify ? ShareSources.Spotify : ShareSources.Rewound,
        Note = Note is null ? null : Text(Note),
        AppVersion = Text(AppVersion),
        MadeAt = MadeAt,
        From = From,
        To = To,
        Totals = new ShareTotals(Pos(Totals?.Minutes ?? 0), Pos(Totals?.Plays ?? 0), Pos(Totals?.Songs ?? 0), Pos(Totals?.Artists ?? 0)),
        TopSongs = [.. (TopSongs ?? []).Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Title)).Take(MaxItems)
            .Select(s => new ShareSong(Text(s.Title), Text(s.Artist), Pos(s.Plays), Pos(s.Minutes)))],
        TopArtists = [.. (TopArtists ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Name)).Take(MaxItems)
            .Select(a => new ShareArtist(Text(a.Name), Pos(a.Plays), Pos(a.Minutes)))],
        TopAlbums = [.. (TopAlbums ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Title)).Take(MaxItems)
            .Select(a => new ShareAlbum(Text(a.Title), Text(a.Artist), Pos(a.Plays)))],
        TopGenres = [.. (TopGenres ?? []).Where(g => g is not null && !string.IsNullOrWhiteSpace(g.Name)).Take(MaxItems)
            .Select(g => new ShareGenre(Text(g.Name), Pos(g.Plays)))],
        MonthlyMinutes = [.. Enumerable.Range(0, 12).Select(i => Pos((MonthlyMinutes ?? []).ElementAtOrDefault(i)))],
    };

    /// <summary>A person's name: one line, at most 40 characters.</summary>
    public static string CleanName(string? name)
    {
        string s = new([.. (name ?? "").Where(c => !char.IsControl(c))]);
        s = s.Trim();
        return s.Length > 40 ? s[..40].Trim() : s;
    }

    static string Text(string? s)
    {
        s = new([.. (s ?? "").Where(c => !char.IsControl(c))]);
        return s.Length > MaxText ? s[..MaxText] : s;
    }

    static int Pos(int n) => Math.Max(0, n);
    static double Pos(double n) => double.IsFinite(n) ? Math.Max(0, n) : 0;
}

public static class ShareSources
{
    public const string Rewound = "rewound";
    public const string Spotify = "spotify";
}

public sealed record ShareTotals(double Minutes, int Plays, int Songs, int Artists);
public sealed record ShareSong(string Title, string Artist, int Plays, double Minutes);
public sealed record ShareArtist(string Name, int Plays, double Minutes);
public sealed record ShareAlbum(string Title, string Artist, int Plays);
public sealed record ShareGenre(string Name, int Plays);
