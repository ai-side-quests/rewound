using Rewound.Core.Diagnostics;
using Rewound.Core.Storage;

namespace Rewound.Core.Friends;

/// <summary>A friend's year as kept in the profile, read back from its share file.</summary>
public sealed record Friend(long Id, FriendRow Row, ShareFile File);

/// <summary>
/// The friends kept in the profile (SPEC §8): adding a share file or a Spotify download, listing a year's, removing.
/// A year compares at most <see cref="Comparison.MaxPeople"/> people, so at most 9 friends a year besides you.
/// </summary>
public static class FriendList
{
    public const int MaxFriends = Comparison.MaxPeople - 1;

    /// <summary>A friend's year from a file or folder: a share file, or a Spotify data download (zip or folder).</summary>
    /// <param name="name">For a Spotify download, the friend's name (required); for a share file, a different name to show.</param>
    /// <param name="year">For a Spotify download, which year (null: its latest).</param>
    public static ShareFile Read(string path, string? name, int? year, string appVersion = "")
    {
        if (File.Exists(path) && path.EndsWith(ShareFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            var f = ShareFile.Read(path);
            return string.IsNullOrWhiteSpace(name) ? f : f.WithName(ShareFile.CleanName(name));
        }
        if (SpotifyImport.Looks(path))
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Say whose Spotify data this is (a name).");
            return SpotifyImport.Read(path, name, year, appVersion: appVersion).File;
        }
        throw new InvalidDataException("That's neither a Rewound share file (.rewound) nor a Spotify data download (a zip or folder with StreamingHistory files).");
    }

    /// <summary>Is there already a friend by this name in that year (adding would replace them)?</summary>
    public static bool Has(RewoundStore store, string name, int year) =>
        store.Friends(year).Any(f => f.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Keeps a friend's year, replacing one with the same name and year.</summary>
    public static long Add(RewoundStore store, ShareFile file)
    {
        if (!Has(store, file.Name, file.Year) && store.Friends(file.Year).Count >= MaxFriends)
            throw new InvalidOperationException($"{file.Year} already has {MaxFriends} friends, the most Rewound compares with you. Remove one first.");
        return store.SaveFriend(file.Name, file.Year, file.Source, file.ToJson());
    }

    /// <summary>A year's friends (all years when null); any that can't be read any more are logged and skipped.</summary>
    public static List<Friend> Load(RewoundStore store, int? year)
    {
        var list = new List<Friend>();
        foreach (var row in store.Friends(year))
        {
            try { list.Add(new Friend(row.Id, row, ShareFile.Parse(row.ShareJson))); }
            catch (InvalidDataException e) { AppLog.Info($"A friend's saved year couldn't be read ({row.Year}): {e.Message}"); }
        }
        return list;
    }
}
