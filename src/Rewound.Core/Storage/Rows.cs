namespace Rewound.Core.Storage;

public static class SnapshotSources
{
    public const string Phone = "phone", ITunes = "itunes", Both = "both", Import = "import";
}

public static class SnapshotKinds
{
    public const string Auto = "auto", Manual = "manual", StartOfYear = "start_of_year", YearEnd = "year_end", Migration = "migration";
    public static readonly string[] All = [Auto, Manual, StartOfYear, YearEnd, Migration];
}

public sealed record DeviceRow(long Id, string? Udid, string Name, DateTimeOffset LinkedAt, DateTimeOffset? RetiredAt);

/// <summary>A song Rewound knows about. Mutable: metadata is refreshed from each snapshot.</summary>
public sealed class TrackRow
{
    public long Id { get; set; }
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Genre { get; set; } = "";
    public long DurationMs { get; set; }
    public DateTimeOffset? DateAdded { get; set; }
    public DateTimeOffset? DatePurchased { get; set; }
    public string? PhonePid { get; set; }
    public string? ITunesPid { get; set; }
    public DateTimeOffset FirstSeen { get; set; }

    /// <summary>When the song entered the library: the earlier of added and purchased (SPEC §4).</summary>
    public DateTimeOffset? Owned => Text.AppleTime.Earliest(DateAdded, DatePurchased);

    public string DisplayArtist => string.IsNullOrWhiteSpace(Artist) ? "Unknown Artist" : Artist.Trim();
}

public sealed record SnapshotRow(long Id, DateTimeOffset TakenAt, string Source, long? DeviceId, string Kind, string? Note)
{
    /// <summary>Imported prototype snapshots hold phone counts.</summary>
    public bool HasPhone => Source is SnapshotSources.Phone or SnapshotSources.Both or SnapshotSources.Import;
    public bool HasITunes => Source is SnapshotSources.ITunes or SnapshotSources.Both;
}

/// <param name="PhoneLinked">Whether the phone's copy was linked to the iTunes one (it had a sync ID). Null: not on the phone, or recorded before schema 5.</param>
public sealed record ObservationRow(
    long SnapshotId, long TrackId, int? PhonePlays, int? PhoneSkips, int? ITunesPlays, DateTimeOffset? LastPlayed, int? Rating,
    bool? PhoneLinked = null);

public sealed record ResetEventRow(long Id, long? DeviceId, DateTimeOffset DetectedAt, long? SnapshotId, string Reason);

public static class ExclusionKinds
{
    public const string Playlist = "playlist", Artist = "artist", Track = "track";
    public static readonly string[] All = [Playlist, Artist, Track];
}

public sealed record ExclusionRow(string Kind, string Value);

/// <summary>A friend's year to compare with: their share file (or Spotify import) as JSON.</summary>
public sealed record FriendRow(long Id, string Name, int Year, string Source, DateTimeOffset AddedAt, string ShareJson);

/// <summary>All of a streamed song's plays, as one spelling of it: how many counted (30 seconds or more), and the time listened.</summary>

/// <summary>What's kept from a streaming service. <see cref="Detailed"/>: it all came from a full history, not a year's summary.</summary>
public sealed record StreamedServiceRow(string Service, int Plays, long Ms, DateTimeOffset First, DateTimeOffset Last, bool Detailed);

/// <summary>A playlist's members (track IDs) as seen in one snapshot, for playlist exclusions.</summary>
public sealed record PlaylistSeenRow(long SnapshotId, string Side, string Name, IReadOnlyList<long> TrackIds);

/// <summary>
/// An iTunes playlist Rewound made (SPEC §7). <see cref="Name"/> is the name Rewound gave it; <see cref="Stopped"/> says
/// why Rewound stopped managing it ("renamed" or "deleted" in iTunes), or null.
/// </summary>
public sealed record RewoundPlaylistRow(string Kind, int Year, string Name, string? ITunesPid, DateTimeOffset? UpdatedAt,
                                        IReadOnlyList<long> TrackIds, string? Stopped);

public sealed record ReportRow(int Year, DateTimeOffset GeneratedAt, bool Finalized, string Json);
