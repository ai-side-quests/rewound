namespace Rewound.Core.Library;

public enum LibrarySource { Phone, ITunes, Import }

/// <summary>One song as a library (phone, iTunes or an import) reports it at one moment.</summary>
public sealed record LibraryTrack
{
    public required LibrarySource Source { get; init; }

    /// <summary>The phone's item_pid as 16 hex digits (phone tracks only).</summary>
    public string? PhonePid { get; init; }

    /// <summary>iTunes Persistent ID as 16 hex digits. On the phone this is item_store.sync_id (NOTES §3).</summary>
    public string? ITunesPid { get; init; }

    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";
    public long DurationMs { get; init; }

    public int Plays { get; init; }
    public int? Skips { get; init; }
    /// <summary>0–100, as both Apple sources store it (20 per star).</summary>
    public int? Rating { get; init; }
    public DateTimeOffset? LastPlayed { get; init; }
    public DateTimeOffset? DateAdded { get; init; }
    public DateTimeOffset? DatePurchased { get; init; }

    /// <summary>True when there's a playable local file (iTunes: a file location; phone: a downloaded asset).</summary>
    public bool? HasLocalFile { get; init; }

    /// <summary>iTunes: the song's file on this PC, as iTunes records it (it may no longer exist).</summary>
    public string? Location { get; init; }

    /// <summary>iTunes: a purchase that lives only in the cloud (not downloaded). Null when the source can't tell.</summary>
    public bool? IsCloudOnly { get; init; }
}

/// <summary>A user playlist (not smart, not system, not a folder). Track IDs are the source's own IDs.</summary>
public sealed record LibraryPlaylist(string Name, string? PersistentId, IReadOnlyList<string> TrackIds);

/// <summary>Everything read from one library at one moment.</summary>
public sealed record LibraryRead(
    LibrarySource Source,
    DateTimeOffset ReadAt,
    IReadOnlyList<LibraryTrack> Tracks,
    IReadOnlyList<LibraryPlaylist> Playlists,
    string Origin);
