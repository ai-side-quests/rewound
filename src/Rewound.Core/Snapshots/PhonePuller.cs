using Rewound.Device;

namespace Rewound.Core.Snapshots;

public sealed record PulledDatabase(string Folder, DateTimeOffset PulledAt, string Udid, string DeviceName, string IosVersion, long Bytes);

/// <summary>
/// Copies the phone's music database into <c>pulls\</c> in the data folder, read-only (SPEC §5). Keeps the newest 10 pulls
/// for diagnostics (SPEC §4).
/// </summary>
public static class PhonePuller
{
    public const int KeepPulls = 10;

    public static PulledDatabase Pull(UsbmuxDevice device, string dataFolder)
    {
        using var phone = PhoneConnection.Open(device);
        var pulledAt = DateTimeOffset.Now;
        var folder = Path.Combine(dataFolder, "pulls", pulledAt.LocalDateTime.ToString("yyyy-MM-dd_HHmmss"));
        List<FileInfo> files;
        try { files = phone.PullMusicDatabase(new DirectoryInfo(folder)); }
        catch
        {
            // Cut off part way: a copy without its -wal file would look like a good, older one.
            try { Directory.Delete(folder, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        Prune(dataFolder);
        return new PulledDatabase(folder, pulledAt, device.Udid, phone.Name, phone.IosVersion, files.Sum(f => f.Length));
    }

    /// <summary>The newest saved pull that has a music database, with when it was taken; null if there's none.</summary>
    public static (string Folder, DateTimeOffset PulledAt)? Latest(string dataFolder)
    {
        var pulls = new DirectoryInfo(Path.Combine(dataFolder, "pulls"));
        if (!pulls.Exists) return null;
        foreach (var d in pulls.GetDirectories().OrderByDescending(d => d.Name))
        {
            if (!File.Exists(Path.Combine(d.FullName, "MediaLibrary.sqlitedb"))) continue;
            return (d.FullName, FolderTime(d) ?? new DateTimeOffset(d.CreationTime));
        }
        return null;
    }

    /// <summary>When a pull was taken, from its folder name (yyyy-MM-dd_HHmmss, local time); null for other names.</summary>
    public static DateTimeOffset? FolderTime(DirectoryInfo folder) =>
        DateTime.TryParseExact(folder.Name, "yyyy-MM-dd_HHmmss", System.Globalization.CultureInfo.InvariantCulture,
                               System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? new DateTimeOffset(t) : null;

    static void Prune(string dataFolder)
    {
        var pulls = new DirectoryInfo(Path.Combine(dataFolder, "pulls"));
        if (!pulls.Exists) return;
        foreach (var old in pulls.GetDirectories().OrderByDescending(d => d.Name).Skip(KeepPulls))
        {
            try { old.Delete(recursive: true); } catch (IOException) { /* in use; try next time */ }
        }
    }
}
