namespace Rewound.Core.Wrapped;

/// <summary>
/// The data behind the all-time view (SPEC §7.11): everything the play counters remember, when the music in the
/// library was found, and the recorded years next to each other. Serialized as JSON; the story pages and share
/// images read it. <see cref="Kind"/> tells it from a year's <see cref="WrappedReport"/>.
/// </summary>
public sealed class AllTimeReport
{
    public string Kind { get; init; } = "allTime";
    public int Schema { get; init; } = 1;
    public string? Profile { get; init; }
    public DateTimeOffset GeneratedAt { get; init; }

    /// <summary>The first and the latest snapshot. Counts from before the first one are included; when they happened isn't known.</summary>
    public DateTimeOffset CountingSince { get; init; }
    public DateTimeOffset UpTo { get; init; }

    public required Totals Totals { get; init; }

    /// <summary>By all-time plays. Copies of a song on different albums (or bought again) are one song here.</summary>
    public List<RankedItem> TopSongs { get; init; } = [];
    public List<RankedItem> TopArtists { get; init; } = [];
    public List<RankedItem> TopAlbums { get; init; } = [];
    public List<RankedItem> TopGenres { get; init; } = [];

    /// <summary>Every year with snapshots, oldest first.</summary>
    public List<RecordedYear> Years { get; init; } = [];

    /// <summary>What was found each year, from the oldest dated song's year to now (years without finds included).</summary>
    public List<YearOfFinds> Finds { get; init; } = [];

    /// <summary>Days a whole library arrived at once. Their songs aren't in <see cref="Finds"/>: when they were found isn't known.</summary>
    public List<MassAddition> MassAdditions { get; init; } = [];

    /// <summary>What streaming services add to the totals and top lists.</summary>
    public List<StreamedPart> Streaming { get; init; } = [];

    public List<string> LeftOut { get; init; } = [];
    public int LeftOutSongs { get; init; }
    public List<string> Notes { get; init; } = [];
}

/// <summary>One recorded year. In first-year mode the numbers cover only the songs added that year, so they aren't a whole year's.</summary>
public sealed record RecordedYear(int Year, bool FirstYear, bool SoFar, double Minutes, int Plays, int Songs, int Artists, RankedItem? TopSong, RankedItem? TopArtist)
{
    /// <summary>The year's numbers include streamed plays.</summary>
    public bool Streamed { get; init; }
}

/// <summary>The songs and artists that entered the library in a year. <see cref="TopArtists"/>: the new artists played most since.</summary>
public sealed record YearOfFinds(int Year, int NewSongs, int NewArtists, List<string> TopArtists, RankedItem? BestSong);

/// <summary>Many songs by many artists added on one day: a library moved from another computer, or a big import.</summary>
public sealed record MassAddition(DateOnly Date, int Songs);
