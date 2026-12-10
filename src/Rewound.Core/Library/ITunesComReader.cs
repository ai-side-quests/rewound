using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Rewound.Core.Text;

namespace Rewound.Core.Library;

/// <summary>
/// Reads the live iTunes library over COM (iTunes.Application), late-bound so no interop assembly is needed.
/// Read-only: this class never sets a property or calls a method that changes iTunes.
/// </summary>
public static class ITunesComReader
{
    // ITUserPlaylistSpecialKind values.
    const int SpecialKindNone = 0, SpecialKindFolder = 4, SpecialKindMusic = 6;
    // ITPlaylistKind / ITTrackKind values.
    const int PlaylistKindUser = 2;
    const int TrackKindFile = 1, TrackKindCd = 2, TrackKindDevice = 4, TrackKindShared = 5;

    public static bool IsITunesRunning() => Process.GetProcessesByName("iTunes").Length > 0;

    /// <summary>Reads every song and user playlist. Starting COM opens iTunes if it isn't running.</summary>
    public static LibraryRead Read(Action<int, int>? progress = null)
    {
        var type = Type.GetTypeFromProgID("iTunes.Application")
            ?? throw new InvalidOperationException("iTunes for Windows isn't installed (no iTunes.Application).");
        object app = Activator.CreateInstance(type)!;
        var readAt = DateTimeOffset.Now;

        object source = Get(app, "LibrarySource");
        object lists = Get(source, "Playlists");

        // Start from the built-in "Music" list (no podcasts or audiobooks), or the whole library. It still holds music
        // videos and voice memos, so every track is filtered as well.
        object? musicList = null;
        var userLists = new List<object>();
        int listCount = Convert.ToInt32(Get(lists, "Count"));
        for (int i = 1; i <= listCount; i++)
        {
            object pl = Get(lists, "Item", i);
            if (Convert.ToInt32(Get(pl, "Kind")) != PlaylistKindUser) continue;
            int special = TryGet(pl, "SpecialKind") is { } sk ? Convert.ToInt32(sk) : SpecialKindNone;
            if (special == SpecialKindMusic) musicList = pl;
            else if (special == SpecialKindNone && TryGet(pl, "Smart") is false && TryGet(pl, "Visible") is not false) userLists.Add(pl);
            else if (special == SpecialKindFolder) { /* folders hold playlists, not songs */ }
        }

        object tracksObj = Get(musicList ?? Get(app, "LibraryPlaylist"), "Tracks");
        int count = Convert.ToInt32(Get(tracksObj, "Count"));
        var tracks = new List<LibraryTrack>(count);
        for (int i = 1; i <= count; i++)
        {
            object t = Get(tracksObj, "Item", i);
            try
            {
                var track = ReadTrack(app, t);
                if (track != null) tracks.Add(track);
            }
            finally { Marshal.ReleaseComObject(t); }
            if (i % 100 == 0) progress?.Invoke(i, count);
        }
        progress?.Invoke(count, count);

        var musicIds = tracks.Select(t => t.ITunesPid!).ToHashSet();
        var playlists = new List<LibraryPlaylist>();
        foreach (var pl in userLists)
        {
            string name = Convert.ToString(Get(pl, "Name")) ?? "";
            if (name.Length == 0) continue;
            object plTracks = Get(pl, "Tracks");
            int n = Convert.ToInt32(Get(plTracks, "Count"));
            var ids = new List<string>(n);
            for (int i = 1; i <= n; i++)
            {
                object t = Get(plTracks, "Item", i);
                try
                {
                    var id = PersistentId(app, t);
                    if (musicIds.Contains(id)) ids.Add(id);
                }
                finally { Marshal.ReleaseComObject(t); }
            }
            if (ids.Count > 0) playlists.Add(new LibraryPlaylist(name, PersistentId(app, pl), ids));   // e.g. "Voice Memos" once its memos are left out
        }

        return new LibraryRead(LibrarySource.ITunes, readAt, tracks, playlists, "iTunes (COM)");
    }

    static LibraryTrack? ReadTrack(object app, object t)
    {
        int kind = Convert.ToInt32(Get(t, "Kind"));
        if (kind is TrackKindCd or TrackKindDevice or TrackKindShared) return null;
        string name = Text(t, "Name");
        double seconds = Convert.ToDouble(Get(t, "Duration"));
        if (name.Length == 0 || seconds <= 0) return null;

        string kindText = Convert.ToString(TryGet(t, "KindAsString")) ?? "";
        if (kindText.Contains("stream", StringComparison.OrdinalIgnoreCase)) return null;
        string genre = Text(t, "Genre");
        if (TryGet(t, "Podcast") is true) return null;
        if (TryGet(t, "VideoKind") is { } vk && Convert.ToInt32(vk) != 0) return null;
        if (kindText.Contains("video", StringComparison.OrdinalIgnoreCase) || kindText.Contains("book", StringComparison.OrdinalIgnoreCase)) return null;
        if (genre is "Audiobooks" or "Podcast" or "Voice Memo" or "Voice Memos") return null;

        string location = kind == TrackKindFile ? Convert.ToString(TryGet(t, "Location")) ?? "" : "";
        int rating = Convert.ToInt32(Get(t, "Rating"));
        bool ratingKindComputed = TryGet(t, "ratingKind") is { } rk && Convert.ToInt32(rk) == 1;

        return new LibraryTrack
        {
            Source = LibrarySource.ITunes,
            ITunesPid = PersistentId(app, t),
            Title = name,
            Artist = Text(t, "Artist"),
            Album = Text(t, "Album"),
            AlbumArtist = Convert.ToString(TryGet(t, "AlbumArtist"))?.Trim() ?? "",
            Genre = genre,
            DurationMs = (long)Math.Round(seconds * 1000),
            Plays = Math.Max(0, Convert.ToInt32(Get(t, "PlayedCount"))),
            Skips = TryGet(t, "SkippedCount") is { } sc ? Math.Max(0, Convert.ToInt32(sc)) : null,
            Rating = rating > 0 && !ratingKindComputed ? Math.Clamp(rating, 0, 100) : null,
            LastPlayed = Value(t, "PlayedDate") is DateTime pd ? AppleTime.FromCom(pd) : null,
            DateAdded = Value(t, "DateAdded") is DateTime da ? AppleTime.FromCom(da) : null,
            HasLocalFile = location.Length > 0,
            Location = location.Length > 0 ? location : null,
        };
    }

    static string PersistentId(object app, object obj)
    {
        int high = Convert.ToInt32(Get(app, "ITObjectPersistentIDHigh", obj));
        int low = Convert.ToInt32(Get(app, "ITObjectPersistentIDLow", obj));
        return AppleTime.Hex(((long)high << 32) | (uint)low);
    }

    /// <summary>A property that may be empty: iTunes returns nothing for blank text and unset dates.</summary>
    static object? Value(object target, string name) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);

    static string Text(object target, string name) => Convert.ToString(Value(target, name))?.Trim() ?? "";

    static object Get(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args)
        ?? throw new InvalidOperationException($"iTunes returned nothing for {name}.");

    /// <summary>For properties only some objects have (e.g. Location on file tracks): null instead of an exception.</summary>
    static object? TryGet(object target, string name)
    {
        try { return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null); }
        catch (Exception e) when (e is TargetInvocationException or MissingMethodException or COMException) { return null; }
    }
}
