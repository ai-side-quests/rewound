namespace MyRewound;

/// <summary>One song from the iTunes library at a point in time.</summary>
public class TrackInfo
{
    public string Id { get; set; } = "";          // iTunes Persistent ID (stable across library rewrites)
    public string Name { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public int Plays { get; set; }                // lifetime play count
    public long DurationMs { get; set; }
    public DateTime? LastPlayed { get; set; }     // local time
    public DateTime? DateAdded { get; set; }      // local time

    /// <summary>Fallback match key when a Persistent ID changes (e.g. library rebuilt).</summary>
    public string CompositeKey =>
        $"{Artist.Trim().ToLowerInvariant()}|{Name.Trim().ToLowerInvariant()}|{Album.Trim().ToLowerInvariant()}";

    public string DisplayArtist => string.IsNullOrWhiteSpace(Artist) ? "Unknown Artist" : Artist.Trim();
}

/// <summary>Full copy of every track's lifetime play count on a given day.</summary>
public class Snapshot
{
    public DateTime TakenLocal { get; set; }
    public string Source { get; set; } = "";
    public List<TrackInfo> Tracks { get; set; } = new();
}

public class RankedItem
{
    public int Rank { get; set; }
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public int Plays { get; set; }
    public double Minutes { get; set; }

    // Filled in when last year's report exists
    public int? PrevRank { get; set; }
    public bool IsNew { get; set; }
}

public class YearReport
{
    public int Year { get; set; }
    public string? Name { get; set; }

    /// <summary>"lifetime" = no baseline yet (all-time counts); "year" = plays since a baseline snapshot.</summary>
    public string Mode { get; set; } = "lifetime";
    public DateTime? BaselineDate { get; set; }
    public DateTime EndDate { get; set; }
    public DateTime GeneratedLocal { get; set; }
    public string LibraryPath { get; set; } = "";

    public int TotalPlays { get; set; }
    public double TotalMinutes { get; set; }
    public int UniqueSongs { get; set; }
    public int UniqueArtists { get; set; }
    public int LibrarySongs { get; set; }

    public List<RankedItem> TopSongs { get; set; } = new();
    public List<RankedItem> TopArtists { get; set; } = new();
    public List<RankedItem> TopAlbums { get; set; } = new();
    public List<RankedItem> TopGenres { get; set; } = new();

    /// <summary>Lifetime mode only: songs last played this year, by all-time plays.</summary>
    public List<RankedItem> OnRotation { get; set; } = new();
    /// <summary>Songs added to the library this year, by plays.</summary>
    public List<RankedItem> NewAdditions { get; set; } = new();
    /// <summary>Year mode only: artists with zero plays before the baseline.</summary>
    public List<RankedItem> NewArtists { get; set; } = new();

    // Comparison against last year's saved report (if any)
    public bool HasPrevious { get; set; }
    public string? PreviousMode { get; set; }
    public int? PrevTotalPlays { get; set; }
    public double? PrevTotalMinutes { get; set; }

    public List<string> Notes { get; set; } = new();
}

public class AppConfig
{
    public string? LibraryPath { get; set; }
    public string? Name { get; set; }
}
