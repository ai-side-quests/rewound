namespace Rewound.Device;

/// <summary>A read-only connection to one iPhone, using the pairing iTunes already made.</summary>
public sealed class PhoneConnection : IDisposable
{
    public const string MusicDatabase = "/iTunes_Control/iTunes/MediaLibrary.sqlitedb";

    readonly LockdownClient _lockdown;
    readonly AfcClient _afc;

    public UsbmuxDevice Device { get; }
    public string Name { get; }
    public string IosVersion { get; }

    PhoneConnection(UsbmuxDevice device, LockdownClient lockdown, AfcClient afc, string name, string ios)
    {
        Device = device;
        _lockdown = lockdown;
        _afc = afc;
        Name = name;
        IosVersion = ios;
    }

    public static PhoneConnection Open(UsbmuxDevice device)
    {
        var pairData = Usbmux.ReadPairRecord(device.Udid)
            ?? throw new IOException("This phone hasn't been paired with this PC. Unlock it, plug it in, tap Trust, and open iTunes once.");
        var pair = PairRecord.Parse(pairData);

        var lockdown = LockdownClient.Connect(device);
        try
        {
            lockdown.StartSession(pair);
            var name = lockdown.GetValue("DeviceName") as string ?? "iPhone";
            var ios = lockdown.GetValue("ProductVersion") as string ?? "?";
            var afc = new AfcClient(lockdown.StartService(device, "com.apple.afc"));
            return new PhoneConnection(device, lockdown, afc, name, ios);
        }
        catch
        {
            lockdown.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Copies the music database and its -wal/-shm journal files into <paramref name="destination"/>.
    /// Recent changes live in the -wal file, so it matters (NOTES §3). Returns the files written.
    /// </summary>
    public List<FileInfo> PullMusicDatabase(DirectoryInfo destination)
    {
        destination.Create();
        var written = new List<FileInfo>();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var bytes = _afc.ReadFile(MusicDatabase + suffix);
            var local = new FileInfo(Path.Combine(destination.FullName, "MediaLibrary.sqlitedb" + suffix));
            if (bytes is null)
            {
                if (suffix == "") throw new IOException("The phone has no music database. Has music ever been synced to it?");
                if (local.Exists) local.Delete();
                continue;
            }
            File.WriteAllBytes(local.FullName, bytes);
            local.Refresh();
            written.Add(local);
        }
        return written;
    }

    /// <summary>A file's or folder's attributes (st_size, st_mtime in ns, st_ifmt...), or null if it doesn't exist.</summary>
    public Dictionary<string, string>? FileInfo(string path) => _afc.GetFileInfo(path);

    /// <summary>A whole file from the phone's media file system, or null if it doesn't exist.</summary>
    public byte[]? ReadFile(string path) => _afc.ReadFile(path);

    /// <summary>The names in a folder on the phone's media file system, or null if it doesn't exist.</summary>
    public List<string>? ListFolder(string path) => _afc.ReadDirectory(path);

    public void Dispose()
    {
        _afc.Dispose();
        _lockdown.Dispose();
    }
}
