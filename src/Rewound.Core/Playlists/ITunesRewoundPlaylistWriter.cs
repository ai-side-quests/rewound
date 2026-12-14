using System.Runtime.InteropServices;
using Rewound.Core.Library;

namespace Rewound.Core.Playlists;

public enum RewoundPlaylistOutcome
{
    /// <summary>Made (or, in a dry run, would be made).</summary>
    Created,
    /// <summary>Its songs were (or would be) replaced with the new ones.</summary>
    Updated,
    /// <summary>iTunes already has exactly these songs in this order.</summary>
    UpToDate,
    /// <summary>Renamed in iTunes, so Rewound leaves it alone.</summary>
    Renamed,
    /// <summary>Deleted in iTunes, so Rewound doesn't make it again.</summary>
    Deleted,
    /// <summary>Not made: iTunes already has a playlist with this name that isn't Rewound's.</summary>
    NameTaken,
    /// <summary>No songs for it yet (or none iTunes has).</summary>
    Empty,
    Failed,
}

/// <param name="ITunesPid">The playlist's persistent ID in iTunes, when it exists (not for a dry-run create).</param>
/// <param name="Added">Songs that are (or would be) new to the playlist.</param>
/// <param name="Removed">Songs that are (or would be) no longer in it.</param>
/// <param name="TrackIds">After applying: the songs now in it, as Rewound track IDs.</param>
public sealed record RewoundPlaylistResult(
    RewoundPlaylistPlan Plan,
    RewoundPlaylistOutcome Outcome,
    bool DryRun,
    string? ITunesPid,
    int Added,
    int Removed,
    IReadOnlyList<(PlaylistSong Song, string Problem)> Problems,
    IReadOnlyList<long>? TrackIds,
    string? Detail)
{
    public bool Ok => Outcome is RewoundPlaylistOutcome.Created or RewoundPlaylistOutcome.Updated or RewoundPlaylistOutcome.UpToDate
                                 or RewoundPlaylistOutcome.Empty
                      && Problems.Count == 0;
}

/// <param name="FolderPid">The "Rewound" folder's persistent ID, if it exists now.</param>
public sealed record RewoundPlaylistWrite(IReadOnlyList<RewoundPlaylistResult> Results, string? FolderPid, bool MadeFolder);

/// <summary>
/// Makes and refreshes Rewound's own playlists in iTunes over COM (SPEC §7). New ones go in a "Rewound" folder. An
/// existing one is found by its persistent ID, never by name, and is only changed while it still has the name Rewound
/// gave it. Refreshing takes its songs out and adds the new ones in rank order. Before a song is taken out, Rewound
/// checks the object belongs to that playlist, so it can only leave the playlist, never the library. No other
/// playlist is ever changed, and none is deleted. A dry run finds everything the same way, then stops short of
/// changing anything.
/// </summary>
public static class ITunesRewoundPlaylistWriter
{
    const int PlaylistKindUser = 2, SpecialKindNone = 0, SpecialKindFolder = 4;

    public static RewoundPlaylistWrite Write(IReadOnlyList<RewoundPlaylistPlan> plans, string? folderPid, bool apply,
                                            Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        object app = Com.ITunes();
        object libraryPlaylist = Com.Need(app, "LibraryPlaylist");
        object library = Com.Need(libraryPlaylist, "Tracks");
        object source = Com.Need(app, "LibrarySource");
        object playlists = Com.Need(source, "Playlists");
        var ctx = new Context(app, library, playlists, folderPid, apply);
        try
        {
            var results = new List<RewoundPlaylistResult>(plans.Count);
            for (int i = 0; i < plans.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Invoke(i, plans.Count);
                results.Add(WriteOne(ctx, plans[i]));
            }
            progress?.Invoke(plans.Count, plans.Count);
            return new RewoundPlaylistWrite(results, ctx.FolderPid, ctx.MadeFolder);
        }
        finally
        {
            Com.Release(ctx.Folder);
            foreach (var o in new[] { playlists, source, library, libraryPlaylist }) Com.Release(o);
        }
    }

    sealed class Context(object app, object library, object playlists, string? folderPid, bool apply)
    {
        public object App { get; } = app;
        public object Library { get; } = library;
        public object Playlists { get; } = playlists;
        public bool Apply { get; } = apply;
        public string? FolderPid { get; set; } = folderPid;
        public object? Folder { get; set; }
        public bool FolderLooked { get; set; }
        public bool MadeFolder { get; set; }
    }

    static RewoundPlaylistResult WriteOne(Context ctx, RewoundPlaylistPlan plan)
    {
        var problems = new List<(PlaylistSong, string)>();
        RewoundPlaylistResult Result(RewoundPlaylistOutcome outcome, string? pid = null, int added = 0, int removed = 0,
                                     IReadOnlyList<long>? trackIds = null, string? detail = null) =>
            new(plan, outcome, !ctx.Apply, pid, added, removed, problems, trackIds, detail);

        object? playlist = null;
        var tracks = new List<(PlaylistSong Song, object Track)>();
        try
        {
            // Find the songs in the library first; a song iTunes no longer has is reported, not fatal.
            foreach (var s in plan.Songs)
            {
                if (Track(ctx.Library, s.ITunesPid!) is { } t) tracks.Add((s, t));
                else problems.Add((s, "iTunes doesn't have this song any more."));
            }
            var wanted = tracks.Select(x => x.Song.ITunesPid!).ToList();

            string? pid = plan.Row?.ITunesPid;
            if (pid != null)
            {
                playlist = ByPid(ctx.Playlists, pid);
                if (playlist is null) return Result(RewoundPlaylistOutcome.Deleted, detail: "It was deleted in iTunes, so Rewound won't make it again unless you recreate it.");
                string name = Convert.ToString(Com.Get(playlist, "Name")) ?? "";
                if (!string.Equals(name, plan.Row!.Name, StringComparison.Ordinal))
                    return Result(RewoundPlaylistOutcome.Renamed, pid, detail: $"It was renamed to \"{name}\" in iTunes, so Rewound leaves it alone.");
                if (!IsRegular(playlist))
                    return Result(RewoundPlaylistOutcome.Failed, pid, detail: "In iTunes this is no longer a regular playlist, so Rewound leaves it alone.");

                var live = Members(ctx.App, playlist);
                if (live.SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase))
                    return Result(RewoundPlaylistOutcome.UpToDate, pid, trackIds: tracks.Select(x => x.Song.TrackId).ToList());
                if (wanted.Count == 0) return Result(RewoundPlaylistOutcome.Empty, pid, detail: "No songs for it right now, so it's left as it is.");

                var liveSet = live.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var wantedSet = wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);
                int added = wantedSet.Count(p => !liveSet.Contains(p)), removed = liveSet.Count(p => !wantedSet.Contains(p));
                if (!ctx.Apply) return Result(RewoundPlaylistOutcome.Updated, pid, added, removed);

                Clear(ctx.App, playlist, pid, problems);
                var now = Add(playlist, tracks, problems);
                return Result(RewoundPlaylistOutcome.Updated, pid, added, removed, now);
            }

            if (wanted.Count == 0) return Result(RewoundPlaylistOutcome.Empty, detail: "No songs for it yet.");
            if (Count(ctx.Playlists, plan.Name) > 0)
                return Result(RewoundPlaylistOutcome.NameTaken, detail: $"iTunes already has a playlist called \"{plan.Name}\" that Rewound didn't make. Rename or delete it, then try again.");
            if (!ctx.Apply) return Result(RewoundPlaylistOutcome.Created, added: wanted.Count);

            string? where = null;
            playlist = Create(ctx, plan.Name, ref where);
            string newPid = Com.PersistentId(ctx.App, playlist);
            var made = Add(playlist, tracks, problems);
            return Result(RewoundPlaylistOutcome.Created, newPid, made.Count, trackIds: made, detail: where);
        }
        catch (Exception e) when (Com.Unwrap(e) is COMException or InvalidOperationException)
        {
            var inner = Com.Unwrap(e);
            return Result(RewoundPlaylistOutcome.Failed, plan.Row?.ITunesPid, detail: inner is COMException c
                ? $"iTunes said no (error 0x{c.HResult:X8}): {c.Message}"
                : inner.Message);
        }
        finally
        {
            foreach (var (_, t) in tracks) Com.Release(t);
            Com.Release(playlist);
        }
    }

    /// <summary>Makes the playlist in the "Rewound" folder, or at the top if the folder can't be had.</summary>
    static object Create(Context ctx, string name, ref string? note)
    {
        if (Folder(ctx) is { } folder)
        {
            try
            {
                if (Com.Call(folder, "CreatePlaylist", name) is { } inFolder) return inFolder;
            }
            catch (Exception e) when (Com.Unwrap(e) is COMException or MissingMethodException) { }
            note = "iTunes wouldn't make it inside the Rewound folder, so it's at the top of your playlists.";
        }
        else note = "iTunes wouldn't make a Rewound folder, so it's at the top of your playlists.";
        return Com.Call(ctx.App, "CreatePlaylist", name) ?? throw new InvalidOperationException("iTunes didn't make the playlist.");
    }

    /// <summary>The "Rewound" folder: the one made before, else one with that name, else a new one.</summary>
    static object? Folder(Context ctx)
    {
        if (ctx.FolderLooked) return ctx.Folder;
        ctx.FolderLooked = true;
        if (ctx.FolderPid != null && ByPid(ctx.Playlists, ctx.FolderPid) is { } byPid)
        {
            if (IsFolder(byPid)) return ctx.Folder = byPid;
            Com.Release(byPid);
        }
        foreach (var f in Find(ctx.Playlists, RewoundPlaylists.FolderName))
        {
            if (ctx.Folder is null && IsFolder(f)) ctx.Folder = f;
            else Com.Release(f);
        }
        if (ctx.Folder is null)
        {
            try
            {
                ctx.Folder = Com.Call(ctx.App, "CreateFolder", RewoundPlaylists.FolderName);
                ctx.MadeFolder = ctx.Folder != null;
            }
            catch (Exception e) when (Com.Unwrap(e) is COMException or MissingMethodException) { return null; }
        }
        if (ctx.Folder != null) ctx.FolderPid = Com.PersistentId(ctx.App, ctx.Folder);
        return ctx.Folder;
    }

    static List<long> Add(object playlist, List<(PlaylistSong Song, object Track)> tracks, List<(PlaylistSong, string)> problems)
    {
        var added = new List<long>();
        foreach (var (song, track) in tracks)
        {
            try
            {
                Com.Release(Com.Call(playlist, "AddTrack", track));
                added.Add(song.TrackId);
            }
            catch (Exception e) when (Com.Unwrap(e) is COMException c) { problems.Add((song, Why(c))); }
        }
        return added;
    }

    /// <summary>
    /// Takes every song out of the playlist, from the end. Each song object is checked to belong to this playlist before
    /// it's deleted: Delete on a library song would delete the song itself.
    /// </summary>
    static void Clear(object app, object playlist, string playlistPid, List<(PlaylistSong, string)> problems)
    {
        object items = Com.Need(playlist, "Tracks");
        try
        {
            for (int i = Convert.ToInt32(Com.Need(items, "Count")); i >= 1; i--)
            {
                object t = Com.Need(items, "Item", i);
                try
                {
                    object? owner = Com.TryGet(t, "Playlist");
                    bool inThisPlaylist;
                    try { inThisPlaylist = owner != null && string.Equals(Com.PersistentId(app, owner), playlistPid, StringComparison.OrdinalIgnoreCase); }
                    finally { Com.Release(owner); }
                    if (!inThisPlaylist)
                        throw new InvalidOperationException("Rewound couldn't confirm a song object belonged to its playlist, so it stopped before changing it.");
                    Com.Call(t, "Delete");
                }
                finally { Com.Release(t); }
            }
        }
        finally { Com.Release(items); }
    }

    static object? ByPid(object playlists, string pid)
    {
        var (high, low) = Com.Split(pid);
        try { return Com.Get(playlists, "ItemByPersistentID", high, low); }
        catch (Exception e) when (Com.Unwrap(e) is COMException) { return null; }
    }

    /// <summary>Every playlist (of any kind) with exactly this name.</summary>
    static List<object> Find(object playlists, string name)
    {
        var found = new List<object>();
        int count = Convert.ToInt32(Com.Need(playlists, "Count"));
        for (int i = 1; i <= count; i++)
        {
            object pl = Com.Need(playlists, "Item", i);
            if (string.Equals(Convert.ToString(Com.Get(pl, "Name")), name, StringComparison.Ordinal)) found.Add(pl);
            else Com.Release(pl);
        }
        return found;
    }

    static int Count(object playlists, string name)
    {
        var found = Find(playlists, name);
        foreach (var f in found) Com.Release(f);
        return found.Count;
    }

    static int SpecialKind(object pl) => Com.TryGet(pl, "SpecialKind") is { } sk ? Convert.ToInt32(sk) : SpecialKindNone;

    /// <summary>A playlist filled by hand: not smart, not built in, not a folder.</summary>
    static bool IsRegular(object pl) =>
        Convert.ToInt32(Com.Need(pl, "Kind")) == PlaylistKindUser && SpecialKind(pl) == SpecialKindNone && Com.TryGet(pl, "Smart") is false;

    static bool IsFolder(object pl) => Convert.ToInt32(Com.Need(pl, "Kind")) == PlaylistKindUser && SpecialKind(pl) == SpecialKindFolder;

    static List<string> Members(object app, object playlist)
    {
        var ids = new List<string>();
        object items = Com.Need(playlist, "Tracks");
        try
        {
            int n = Convert.ToInt32(Com.Need(items, "Count"));
            for (int i = 1; i <= n; i++)
            {
                object t = Com.Need(items, "Item", i);
                try { ids.Add(Com.PersistentId(app, t)); }
                finally { Com.Release(t); }
            }
        }
        finally { Com.Release(items); }
        return ids;
    }

    static object? Track(object library, string pid)
    {
        var (high, low) = Com.Split(pid);
        try { return Com.Get(library, "ItemByPersistentID", high, low); }
        catch (Exception e) when (Com.Unwrap(e) is COMException) { return null; }
    }

    static string Why(COMException c) => c.HResult == Sync.ITunesPlayWriter.ObjectLocked
        ? "iTunes won't add this (often a purchase that isn't downloaded). Download it in iTunes, then try again."
        : $"iTunes said no (error 0x{c.HResult:X8}): {c.Message}";
}
