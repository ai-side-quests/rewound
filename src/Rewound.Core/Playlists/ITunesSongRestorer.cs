using System.Runtime.InteropServices;
using Rewound.Core.Library;
using static Rewound.Core.Playlists.ITunesRewoundPlaylistWriter;

namespace Rewound.Core.Playlists;

public enum RestoreOutcome
{
    /// <summary>Applied: the song is back in the playlist.</summary>
    Added,
    /// <summary>Dry run: the song would be added.</summary>
    WouldAdd,
    /// <summary>The iTunes playlist already has it.</summary>
    AlreadyThere,
    /// <summary>iTunes doesn't have the song.</summary>
    NoSong,
    /// <summary>iTunes has no such playlist, or more than one, or it isn't one that songs can be added to.</summary>
    NoPlaylist,
    Failed,
}

public sealed record RestoreResult(DroppedSong Song, RestoreOutcome Outcome, string? Detail = null)
{
    public bool Ok => Outcome is RestoreOutcome.Added or RestoreOutcome.WouldAdd or RestoreOutcome.AlreadyThere;
    /// <summary>The song is in the playlist now, so it needn't be listed any more.</summary>
    public bool IsBack => Outcome is RestoreOutcome.Added or RestoreOutcome.AlreadyThere;
}

/// <summary>
/// Puts songs a sync dropped back into the user's iTunes playlists over COM (SPEC §9), at the end of each. It only ever
/// adds: nothing is taken out, reordered, renamed or made, and a song that's already there isn't added twice. A dry run
/// checks each playlist and song the same way, then stops short of adding. The next sync takes them to the phone.
/// </summary>
public static class ITunesSongRestorer
{
    public static IReadOnlyList<RestoreResult> Restore(IReadOnlyList<DroppedSong> songs, bool apply,
                                                       Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        object app = Com.ITunes();
        object? libraryPlaylist = null, library = null, source = null, playlists = null;
        try
        {
            libraryPlaylist = Com.Need(app, "LibraryPlaylist");
            library = Com.Need(libraryPlaylist, "Tracks");
            source = Com.Need(app, "LibrarySource");
            playlists = Com.Need(source, "Playlists");
            var results = new List<RestoreResult>(songs.Count);
            foreach (var group in songs.GroupBy(s => s.Playlist, StringComparer.Ordinal))
            {
                cancel.ThrowIfCancellationRequested();
                RestoreTo(app, library, playlists, group.Key, [.. group], apply, results, () => progress?.Invoke(results.Count, songs.Count));
            }
            return results;
        }
        finally
        {
            foreach (var o in new[] { playlists, source, library, libraryPlaylist }) Com.Release(o);
        }
    }

    static void RestoreTo(object app, object library, object playlists, string name, List<DroppedSong> songs, bool apply,
                          List<RestoreResult> results, Action progress)
    {
        void Say(DroppedSong song, RestoreOutcome outcome, string? detail = null)
        {
            results.Add(new RestoreResult(song, outcome, detail));
            progress();
        }

        List<object> matches = [];
        int done = 0;
        try
        {
            matches = Find(playlists, name);
            string? problem = matches.Count switch
            {
                0 => $"iTunes has no playlist called \"{name}\".",
                > 1 => $"iTunes has {matches.Count} playlists called \"{name}\", so Rewound can't tell which one it was.",
                _ => IsRegular(matches[0]) ? null : $"\"{name}\" isn't a regular playlist in iTunes, so songs can't be added to it.",
            };
            if (problem != null)
            {
                foreach (var s in songs) { done++; Say(s, RestoreOutcome.NoPlaylist, problem); }
                return;
            }

            var members = Members(app, matches[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var s in songs)
            {
                done++;
                if (s.Song.ITunesPid is not { } pid) { Say(s, RestoreOutcome.NoSong, "iTunes doesn't have this song. Download it in iTunes, then take a snapshot."); continue; }
                if (members.Contains(pid)) { Say(s, RestoreOutcome.AlreadyThere); continue; }
                object? track = Track(library, pid);
                if (track is null) { Say(s, RestoreOutcome.NoSong, "iTunes doesn't have this song any more."); continue; }
                try
                {
                    if (!apply) { Say(s, RestoreOutcome.WouldAdd); continue; }
                    Com.Release(Com.Call(matches[0], "AddTrack", track));
                    members.Add(pid);
                    Say(s, RestoreOutcome.Added);
                }
                catch (Exception e) when (Com.Unwrap(e) is COMException c) { Say(s, RestoreOutcome.Failed, Why(c)); }
                finally { Com.Release(track); }
            }
        }
        catch (Exception e) when (Com.Unwrap(e) is COMException c)
        {
            foreach (var s in songs.Skip(done)) Say(s, RestoreOutcome.Failed, Why(c));
        }
        finally
        {
            foreach (var m in matches) Com.Release(m);
        }
    }
}
