using Rewound.Device;

// Temporary milestone-1 test: prove C# can read the iPhone's music database (read-only).
// Usage: Rewound.Cli phone-test <output folder>

if (args.Length != 2 || args[0] != "phone-test")
{
    Console.WriteLine("Usage: Rewound.Cli phone-test <output folder>");
    return 2;
}

try
{
    var devices = Usbmux.ListDevices();
    Console.WriteLine($"Apple Mobile Device Service sees {devices.Count} device(s):");
    foreach (var d in devices) Console.WriteLine($"  #{d.DeviceId}  {d.Udid}  ({d.ConnectionType})");
    if (devices.Count == 0)
    {
        Console.WriteLine("Plug in your iPhone, unlock it, and try again.");
        return 1;
    }

    var device = devices.FirstOrDefault(d => d.ConnectionType == "USB") ?? devices[0];
    using var phone = PhoneConnection.Open(device);
    Console.WriteLine($"Connected to \"{phone.Name}\" (iOS {phone.IosVersion}) over {device.ConnectionType}.");

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var files = phone.PullMusicDatabase(new DirectoryInfo(args[1]));
    foreach (var f in files) Console.WriteLine($"  copied {f.Name,-28} {f.Length,12:N0} bytes");
    Console.WriteLine($"Done in {sw.Elapsed.TotalSeconds:0.0} s. Nothing on the phone was changed.");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Failed: {e.Message}");
    Console.Error.WriteLine(e);
    return 1;
}
