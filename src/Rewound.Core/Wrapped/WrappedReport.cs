namespace Rewound.Core.Wrapped;

/// <summary>
/// The data behind "Rewind my year" (SPEC §7). Serialized as JSON; the app's story pages and share images read it.
/// Counts are whole plays; plays spread across snapshot gaps are estimates and say so.
/// </summary>
public sealed class WrappedReport
{
    public int Schema { get; init; } = 1;
    public int Year { get; init; }
    public string? Profile { get; init; }

    /// <summary>"year": counted from a start-of-year snapshot. "firstYear": no start snapshot (SPEC §6 first-year mode).</summary>
    public string Mode { get; init; } = "year";
    public DateTimeOffset GeneratedAt { get; init; }
    public required Period Period { get; init; }

    public required Totals Totals { get; init; }

    /// <summary>What streaming services add to the totals, top lists and calendar. Empty without any, and in reports saved before 0.13.0.</summary>
    public List<StreamedPart> Streaming { get; init; } = [];

    /// <summary>Top 50. In first-year mode, from songs added this year (exact counts) when there are enough of them.</summary>
    public List<RankedItem> TopSongs { get; init; } = [];
    public List<RankedItem> TopArtists { get; init; } = [];
    public List<RankedItem> TopAlbums { get; init; } = [];
    public List<RankedItem> TopGenres { get; init; } = [];

    /// <summary>What the top lists are built from: "year" (plays this year), "exact" (songs added this year) or "allTime".</summary>
    public string TopListsFrom { get; init; } = "year";

    /// <summary>First-year mode: older songs by all-time plays, last played this year ("All-time favorites (still playing)").</summary>
    public List<RankedItem>? AllTimeFavorites { get; init; }

    public List<MonthSummary> ByMonth { get; init; } = [];
    public RankedItem? SongOfTheSummer { get; init; }
    public WeekSummary? BusiestWeek { get; init; }
    public List<SeasonSummary> Seasons { get; init; } = [];

    public List<RankedItem> NewDiscoveries { get; init; } = [];
    /// <summary>The most-played songs by this year's new artists (for the New Discoveries playlist).</summary>
    public List<RankedItem> NewDiscoverySongs { get; init; } = [];
    /// <summary>Null when there isn't two years of data yet (the page is hidden).</summary>
    public List<RankedItem>? Comebacks { get; init; }
    /// <summary>The most-played songs by the comeback artists (for the Comebacks playlist); null with <see cref="Comebacks"/>.</summary>
    public List<RankedItem>? ComebackSongs { get; init; }
    /// <summary>Songs with many all-time plays but none in the six months before the end snapshot, by all-time plays.</summary>
    public List<RankedItem> ForgottenFavorites { get; init; } = [];
    public List<RankedItem> MostSkipped { get; init; } = [];
    public List<RankedItem> BestNewAdditions { get; init; } = [];
    public List<ObsessedItem> MostObsessed { get; init; } = [];
    public required DiscoveryTimeline Discovery { get; init; }

    /// <summary>Exclusions in effect (SPEC §6), as they read in a sentence, and how many songs they cover.</summary>
    public List<string> LeftOut { get; init; } = [];
    public int LeftOutSongs { get; init; }

    /// <summary>Small data-quality footnotes, never errors (SPEC §7).</summary>
    public List<string> Notes { get; init; } = [];
}

/// <summary>
/// What a streaming service adds to the totals and top lists (SPEC §6). <see cref="UpTo"/>: the last stream in the
/// download, so plays after it are missing until a newer one is added.
/// </summary>
public sealed record StreamedPart(string Service, double Minutes, int Plays, DateTimeOffset UpTo)
{
    /// <summary>Plays of holiday songs left out of the numbers above, when the user leaves them out.</summary>
    public int HolidayPlays { get; init; }
}

public sealed record Period(
    DateTimeOffset From, DateTimeOffset To, long? StartSnapshotId, long EndSnapshotId, DateTimeOffset? StartSnapshotAt, DateTimeOffset EndSnapshotAt);

public sealed class Totals
{
    /// <summary>Minutes this year. In first-year mode: songs added this year only (exact).</summary>
    public double Minutes { get; init; }
    public int Plays { get; init; }
    public int Songs { get; init; }
    public int Artists { get; init; }
    public double Hours => Math.Round(Minutes / 60, 1);

    /// <summary>First-year mode: all-time minutes of older songs still played this year. Never added to <see cref="Minutes"/>.</summary>
    public double? AllTimeMinutesOfOlderSongs { get; init; }

    /// <summary>Change in minutes against last year's finalized Rewind, when there is one.</summary>
    public double? MinutesChangePercent { get; init; }
}

/// <summary>One row of a ranked list. <see cref="Key"/> is stable across years, for ▲/▼/NEW.</summary>
public sealed record RankedItem(int Rank, string Key, string Title, string Subtitle, int Plays, double Minutes)
{
    public int? PreviousRank { get; init; }
    public bool IsNew { get; init; }
    public int? Skips { get; init; }
    public long? TrackId { get; init; }
}

public sealed record MonthSummary(int Month, double Minutes, int Plays, RankedItem? TopSong, RankedItem? TopArtist, bool Estimated);

public sealed record WeekSummary(DateOnly Start, double Minutes, int Plays, bool Estimated);

public sealed record SeasonSummary(string Season, double Minutes, int Plays);

public sealed record ObsessedItem(int Rank, string Key, string Title, string Subtitle, int Plays, int DaysOwned, double PlaysPerDay, DateTimeOffset Owned, long TrackId);

public sealed class DiscoveryTimeline
{
    public List<DiscoveryMonth> Months { get; init; } = [];
    public DiscoveryMonth? BiggestMonth { get; init; }
    public int NewArtists { get; init; }
    public int NewSongs { get; init; }
}

public sealed record DiscoveryMonth(int Month, int NewSongs, List<string> NewArtists);
