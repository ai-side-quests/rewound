using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewound.App.Helpers;
using Rewound.Core.Diagnostics;
using Rewound.Core.Snapshots;
using Rewound.Device;

namespace Rewound.App.Services;

/// <summary>
/// The status bar's iPhone and iTunes pills and the last snapshot. Polls every few seconds off the UI thread:
/// usbmux for phones (a phone's name needs a lockdown session, so it's asked once and remembered) and the process
/// list for iTunes. Nothing here talks to iTunes itself, so a slow iTunes can't hold the window up.
/// </summary>
public sealed partial class StatusMonitor : ObservableObject
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(3), InTheTray = TimeSpan.FromSeconds(30);
    readonly Profile _profile;
    readonly DispatcherTimer _timer;
    readonly Dictionary<string, (string? Name, DateTime AskedAt)> _names = [];
    readonly HashSet<string> _reported = [];
    HashSet<string> _linked = [];
    /// <summary>The linked phone as last seen over Wi-Fi, and when: it naps, so it's shown a little longer.</summary>
    WifiPhone? _onWifi;
    sealed record WifiPhone(string Udid, string Name, DateTime At);
    bool _polling;

    public StatusMonitor(Profile profile)
    {
        _profile = profile;
        _timer = new DispatcherTimer { Interval = Every };
        _timer.Tick += (_, _) => Poll();
    }

    [ObservableProperty] public partial string PhoneText { get; set; } = "Looking for iPhone";
    [ObservableProperty] public partial string PhoneTone { get; set; } = "neutral";
    [ObservableProperty] public partial string PhoneTip { get; set; } = "";
    [ObservableProperty] public partial string ITunesText { get; set; } = "iTunes";
    [ObservableProperty] public partial string ITunesTone { get; set; } = "neutral";
    [ObservableProperty] public partial string ITunesTip { get; set; } = "";
    [ObservableProperty] public partial string LastSnapshotText { get; set; } = "";
    /// <summary>A linked phone is connected and answering (or napping on Wi-Fi: seen there moments ago).</summary>
    [ObservableProperty] public partial bool IsPhoneReady { get; set; }
    /// <summary>The linked phone was on Wi-Fi moments ago, so a snapshot should wait for it if it's napping.</summary>
    public bool IsPhoneOnWifi => _onWifi is { } seen && DateTime.UtcNow - seen.At < PhoneFinder.WifiPatience;

    /// <summary>An iPhone is plugged in, but Apple's iPhone connection isn't running, so nothing can reach it.</summary>
    [ObservableProperty] public partial bool IsPhoneUnreachable { get; set; }

    public void Start()
    {
        Refresh();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    /// <summary>While the window is hidden in the tray, poll every 30 seconds instead of every 3 (SPEC §5).</summary>
    public bool Background
    {
        get => _timer.Interval == InTheTray;
        set => _timer.Interval = value ? InTheTray : Every;
    }

    /// <summary>Re-reads the profile (linked phones, last snapshot) and polls now: after a snapshot or a link.</summary>
    public void Refresh()
    {
        // No profile yet (first run): don't make one just to show the status bar; setup makes it.
        if (!_profile.Exists)
        {
            _linked = [];
            LastSnapshotText = "No snapshots yet";
            Poll();
            return;
        }
        try
        {
            using var store = _profile.Open();
            _linked = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).Select(d => d.Udid!).ToHashSet();
            var last = store.Snapshots().LastOrDefault();
            LastSnapshotText = last is null ? "No snapshots yet" : $"Last snapshot {last.TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Couldn't read the profile for the status bar.", e);
            LastSnapshotText = "Data folder unavailable";
        }
        Poll();
    }

    async void Poll()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var (phone, itunes) = await Task.Run(() => (
                Check<(string Text, string Tone, string Tip, bool Unreachable)>(ProbePhone, e => ("Can't check iPhone", "warn", Tip(e, "iPhone"), false)),
                Check(ProbeITunes, e => ("Can't check iTunes", "warn", Tip(e, "iTunes")))));
            (PhoneText, PhoneTone, PhoneTip, _) = phone;
            IsPhoneReady = phone.Tone == "good";
            IsPhoneUnreachable = phone.Unreachable;
            (ITunesText, ITunesTone, ITunesTip) = itunes;
        }
        // A background check never opens an error box: it runs every few seconds, so it would open one each time.
        catch (Exception e) { Report(e); }
        finally { _polling = false; }
    }

    /// <summary>Runs a probe; if it fails, logs why (once) and shows <paramref name="failed"/> in the pill instead.</summary>
    T Check<T>(Func<T> probe, Func<Exception, T> failed)
    {
        try { return probe(); }
        catch (Exception e)
        {
            Report(e);
            return failed(e);
        }
    }

    static string Tip(Exception e, string what) => Problems.IsDotNetUpdated(e)
        ? Problems.RestartText
        : $"Rewound couldn't check for {what}. The details are in the log.";

    /// <summary>Logs a failed check the first time it happens, not every few seconds after.</summary>
    void Report(Exception e)
    {
        lock (_reported)
            if (!_reported.Add($"{e.GetType().FullName}: {e.Message}")) return;
        AppLog.Error("A status check failed.", e);
    }

    (string Text, string Tone, string Tip, bool Unreachable) ProbePhone()
    {
        List<UsbmuxDevice> devices;
        try { devices = Usbmux.ListDevices(); }
        catch (IOException)
        {
            // Apple's connection isn't running. If Windows sees an iPhone on USB, say why Rewound can't reach it.
            string advice = AppleConnection.Advice(AppleConnection.HelperEnabled());
            return AppleConnection.IPhonePluggedIn()
                ? ("Can't reach iPhone", "warn", $"Your iPhone is plugged in. {advice}", true)
                : ("No iPhone", "neutral", advice, false);
        }
        var linked = PhoneFinder.Pick(devices, _linked);
        if (linked is null && _onWifi is { } seen && IsPhoneOnWifi && _linked.Contains(seen.Udid))
            return ("iPhone connected", "good", $"\"{seen.Name}\" is on Wi-Fi. It naps now and then, so a snapshot may wait for it a moment.", false);
        if (linked is null || !PhoneFinder.IsWifi(linked)) _onWifi = null;
        if (devices.Count == 0) return ("No iPhone", "neutral", "Plug your iPhone in with a cable (or turn on Wi-Fi sync in iTunes).", false);

        var d = linked ?? devices.OrderBy(x => PhoneFinder.IsWifi(x) ? 1 : 0).First();
        string? name = Name(d);
        string how = PhoneFinder.IsWifi(d) ? "over Wi-Fi" : "by cable";
        if (name is null) return ("Unlock your iPhone", "warn", "An iPhone is connected, but it's locked or hasn't trusted this PC. Unlock it and tap Trust if it asks.", false);
        if (!_linked.Contains(d.Udid)) return ("iPhone not linked", "info", $"\"{name}\" is connected {how}, but it isn't linked to this profile. Link it in Settings.", false);
        if (PhoneFinder.IsWifi(d)) _onWifi = new(d.Udid, name, DateTime.UtcNow);
        return ("iPhone connected", "good", $"\"{name}\" is connected {how}.", false);
    }

    /// <summary>The phone's name, asked once (and again every 30 seconds while it can't be read).</summary>
    string? Name(UsbmuxDevice d)
    {
        if (_names.TryGetValue(d.Udid, out var known) && (known.Name != null || DateTime.UtcNow - known.AskedAt < TimeSpan.FromSeconds(30)))
            return known.Name;
        string? name = PhoneLinker.TryName(d);
        _names[d.Udid] = (name, DateTime.UtcNow);
        return name;
    }

    static (string Text, string Tone, string Tip) ProbeITunes()
    {
        var running = Process.GetProcessesByName("iTunes");
        try
        {
            if (running.Length == 0) return ("iTunes closed", "neutral", "Rewound reads iTunes' saved library file while iTunes is closed.");
            // Until its window has a title, iTunes is still starting (it can take minutes) and won't answer yet.
            bool ready = running.Any(p => { try { return p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0; } catch (InvalidOperationException) { return false; } });
            return ready
                ? ("iTunes open", "good", "Snapshots read the library from iTunes itself.")
                : ("iTunes starting", "warn", "iTunes is still starting. Until it's ready, snapshots read its saved library file.");
        }
        finally
        {
            foreach (var p in running) p.Dispose();
        }
    }
}
