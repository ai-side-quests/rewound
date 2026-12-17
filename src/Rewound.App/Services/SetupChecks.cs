using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Win32;
using Rewound.Core.Diagnostics;

namespace Rewound.App.Services;

public enum CheckState { Good, Warn, Bad }

/// <summary>One line of the setup checks: what was found, and what to do about it.</summary>
public sealed record CheckResult(string Title, string Detail, CheckState State, string? ActionText = null, string? ActionTarget = null)
{
    public string Tone => State switch { CheckState.Good => "good", CheckState.Warn => "warn", _ => "bad" };
    public string Glyph => State switch { CheckState.Good => Helpers.Glyphs.Check, CheckState.Warn => Helpers.Glyphs.Warning, _ => Helpers.Glyphs.Error };
    public bool HasAction => ActionText != null;
}

/// <summary>
/// The first-run checks (SPEC §3): is iTunes installed, is Apple's iPhone connection running, and are any of the
/// Store apps installed that take over iTunes (NOTES §1), and whether Wi-Fi sync will make iTunes slow to open
/// (NOTES §6). Only looks; changes nothing.
/// </summary>
public static class SetupChecks
{
    public const string ITunesDownload = "https://www.apple.com/itunes/download/win64";

    public const string SlowStartTitle = "iTunes takes about 5 minutes to open";
    public const string SlowStartAdvice =
        "\u201cSync with this iPhone over Wi-Fi\u201d is on, and Apple's Bonjour service isn't installed, so every time iTunes starts it spends almost 5 minutes looking for your iPhone on Wi-Fi before its window opens. " +
        "To fix it, plug in your iPhone, click its icon in iTunes, and on Summary untick \u201cSync with this iPhone over Wi-Fi\u201d, then click Apply. Syncing with the cable works as before. " +
        "To keep Wi-Fi sync, install Apple's Bonjour service instead; that fixes it too. Windows 11 may then show \u201cThis module is blocked from loading into the Local Security Authority\u201d about mdnsNSP.dll at startup: iTunes doesn't need that part, so you can tick \u201cDon't show this message again\u201d.";
    /// <summary>Apple's Bonjour download page (Bonjour Print Services for Windows). Apple may move it.</summary>
    public const string BonjourDownload = "https://support.apple.com/en-us/106380";
    const string InstalledApps = "ms-settings:appsfeatures";
    const string DeviceService = "Apple Mobile Device Service";

    /// <summary>Apple's Store apps that leave iTunes showing only podcasts and audiobooks while they're installed.</summary>
    static readonly (string Package, string Name)[] Conflicting =
    [
        ("AppleInc.AppleMusic", "Apple Music"),     // package names by prefix: AppleInc.AppleMusicWin and the like
        ("AppleInc.AppleDevices", "Apple Devices"),
        ("AppleInc.AppleTV", "Apple TV"),
    ];

    public static List<CheckResult> Run()
    {
        var packages = AppPackages();
        var itunes = FindITunes(packages);
        var results = new List<CheckResult>();

        results.Add(itunes switch
        {
            { Store: true } => new("iTunes is installed", "The Microsoft Store version. Rewound reads its library and play counts.", CheckState.Good),
            { Path: not null } => new("iTunes is installed", $"Version {itunes.Version ?? "unknown"}. Rewound reads its library and play counts.", CheckState.Good),
            _ => new("iTunes isn't installed",
                "Rewound needs iTunes for Windows: it holds your library and connects your iPhone. Get the Windows installer from Apple, install it, then check again.",
                CheckState.Bad, "Get iTunes", ITunesDownload),
        });

        bool answers = PhoneConnectionAnswers();
        bool service = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{DeviceService}") is { } key && Dispose(key);
        bool helperOff = itunes.Store && AppleConnection.HelperEnabled() == false;
        results.Add((answers, itunes.Found, itunes.Store, service) switch
        {
            // Store iTunes: its connection starts with iTunes, or at sign-in from a startup app that ships turned off.
            (true, _, true, _) when helperOff => new("Apple's iPhone connection is running, for now",
                $"It started with iTunes and stops when you restart. Turn on \"{AppleConnection.HelperName}\" in Windows' startup apps so your iPhone connects without opening iTunes.",
                CheckState.Warn, "Open startup apps", AppleConnection.StartupApps),
            (true, _, _, _) => new("Apple's iPhone connection is running", "Rewound uses it to read your phone's music library. It only reads; it never writes to the phone.", CheckState.Good),
            (false, true, true, _) when helperOff => new("Apple's iPhone connection isn't running",
                $"Open iTunes once (it can take a few minutes the first time), then check again. To have it start with Windows, turn on \"{AppleConnection.HelperName}\" in startup apps.",
                CheckState.Warn, "Open startup apps", AppleConnection.StartupApps),
            (false, false, _, _) => new("No iPhone connection yet", "It comes with iTunes.", CheckState.Bad),
            (false, true, true, _) => new("Apple's iPhone connection isn't running",
                "It starts with iTunes. Open iTunes once (it can take a few minutes the first time), then check again.", CheckState.Warn),
            (false, true, false, true) => new("Apple Mobile Device Service isn't running",
                "Restart the PC, or start \"Apple Mobile Device Service\" in Windows' Services app, then check again.", CheckState.Warn),
            _ => new("Apple Mobile Device Service is missing",
                "It's part of iTunes. Reinstall iTunes from Apple's Windows installer, then check again.", CheckState.Warn, "Get iTunes", ITunesDownload),
        });

        var conflicts = Conflicting.Where(c => packages.Any(p => p.Name.StartsWith(c.Package, StringComparison.OrdinalIgnoreCase))).Select(c => c.Name).ToList();
        results.Add(conflicts.Count == 0
            ? new("No apps that take over iTunes", "Apple Music, Apple Devices and Apple TV for Windows aren't installed.", CheckState.Good)
            : new($"{Join(conflicts)} {(conflicts.Count == 1 ? "is" : "are")} installed",
                $"While {(conflicts.Count == 1 ? "it is" : "they are")}, iTunes only shows podcasts and audiobooks, so Rewound can't read your music. Uninstall {(conflicts.Count == 1 ? "it" : "them")} in Settings > Apps > Installed apps, then check again. Your music files aren't touched.",
                CheckState.Bad, "Open Installed apps", InstalledApps));

        if (WifiSyncCheck.SlowStartDevices() > 0) results.Add(new(SlowStartTitle, SlowStartAdvice, CheckState.Warn, "Get Bonjour from Apple", BonjourDownload));
        return results;
    }

    static bool Dispose(RegistryKey key) { key.Dispose(); return true; }

    static string Join(List<string> names) => names.Count switch
    {
        1 => names[0],
        2 => $"{names[0]} and {names[1]}",
        _ => $"{string.Join(", ", names[..^1])} and {names[^1]}",
    };

    sealed record ITunesInstall(bool Store, string? Path, string? Version)
    {
        public bool Found => Store || Path != null;
    }

    static ITunesInstall FindITunes(List<(string Name, string Version)> packages)
    {
        if (packages.Any(p => p.Name.Equals("AppleInc.iTunes", StringComparison.OrdinalIgnoreCase))) return new(true, null, null);

        string? path = null;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Apple Computer, Inc.\iTunes");
            if (key?.GetValue("InstallDir") is string dir && File.Exists(Path.Combine(dir, "iTunes.exe"))) path = Path.Combine(dir, "iTunes.exe");
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Error("Couldn't read iTunes' registry key.", e);
        }
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            if (path != null) break;
            string candidate = Path.Combine(Environment.GetFolderPath(folder), "iTunes", "iTunes.exe");
            if (File.Exists(candidate)) path = candidate;
        }
        return new(false, path, path is null ? null : FileVersionInfo.GetVersionInfo(path).ProductVersion);
    }

    /// <summary>The current user's Store app packages (name, version). Empty when Windows won't say.</summary>
    static List<(string Name, string Version)> AppPackages()
    {
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            return [.. manager.FindPackagesForUser(string.Empty)
                .Where(p => p.Id.Name.StartsWith("AppleInc.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (p.Id.Name, $"{p.Id.Version.Major}.{p.Id.Version.Minor}.{p.Id.Version.Build}"))];
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            AppLog.Error("Couldn't list the installed Store apps.", e);
            return [];
        }
    }

    /// <summary>Apple's phone connection (usbmux) listens on this port, from the service or from Store iTunes.</summary>
    static bool PhoneConnectionAnswers()
    {
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync("127.0.0.1", 27015).Wait(TimeSpan.FromMilliseconds(800)) && client.Connected;
        }
        catch (Exception e) when (e is SocketException or AggregateException or ObjectDisposedException)
        {
            return false;
        }
    }
}
