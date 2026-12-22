using System.ComponentModel;
using System.Windows.Threading;
using Rewound.App.ViewModels;
using Rewound.Core.Diagnostics;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;

namespace Rewound.App.Services;

/// <summary>
/// What Rewound does by itself while it runs (SPEC §5): a snapshot when the linked iPhone connects, at most one a
/// day, and the reminders. Snapshots run on the Snapshots page like any other, so they show there.
/// </summary>
public sealed class Automation
{
    /// <summary>Give a phone that was just plugged in a moment: it may be asking to trust, or iTunes may be syncing.</summary>
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(45);
    /// <summary>After a failed try (the phone locked, say), wait this long before the next.</summary>
    static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(20);
    const int TriesPerDay = 3;

    readonly Profile _profile;
    readonly StatusMonitor _status;
    readonly SnapshotsViewModel _snapshots;
    readonly DispatcherTimer _settle = new() { Interval = Settle };
    readonly DispatcherTimer _check = new() { Interval = TimeSpan.FromMinutes(2) };   // then every 30 minutes
    DateTime _day, _lastTry;
    int _tries;
    bool _toldUnreachable, _waiting;

    public Automation(Profile profile, StatusMonitor status, SnapshotsViewModel snapshots)
    {
        _profile = profile;
        _status = status;
        _snapshots = snapshots;
        _settle.Tick += (_, _) => { _settle.Stop(); _ = TrySnapshot(); };
        _check.Tick += (_, _) =>
        {
            _check.Interval = TimeSpan.FromMinutes(30);
            CheckReminders();
            if (_status.IsPhoneReady) _ = TrySnapshot();   // still connected on a new day: that day's snapshot
        };
    }

    /// <summary>
    /// Shows a notification (title, text, the page a click opens). Set only while the tray icon is there: without
    /// it, reminders wait for Home's banner instead, and aren't marked as given.
    /// </summary>
    public Action<string, string, Page>? Notify { get; set; }

    /// <summary>True while automatic snapshots should wait (setup is on screen and will offer the first one).</summary>
    public Func<bool>? Paused { get; set; }

    public void Start()
    {
        _status.PropertyChanged += PhoneChanged;
        _check.Start();
        if (_status.IsPhoneReady) _settle.Start();
    }

    public void Stop()
    {
        _status.PropertyChanged -= PhoneChanged;
        _settle.Stop();
        _check.Stop();
    }

    void PhoneChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Plugged in but out of reach (Apple's connection isn't running): say so, once a run, while snapshots are on.
        if (e.PropertyName == nameof(StatusMonitor.IsPhoneUnreachable) && _status.IsPhoneUnreachable && !_toldUnreachable && AutoSnapshotsOn())
        {
            _toldUnreachable = true;
            Notify?.Invoke("Rewound can't reach your iPhone", AppleConnection.Advice(AppleConnection.HelperEnabled()), Page.Settings);
        }
        if (e.PropertyName != nameof(StatusMonitor.IsPhoneReady)) return;
        _settle.Stop();
        if (_status.IsPhoneReady) _settle.Start();
    }

    bool AutoSnapshotsOn()
    {
        if (!_profile.Exists) return false;
        try { using var store = _profile.Open(); return ProfileSettings.Schedule(store).AutoSnapshots; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { return false; }
    }

    async Task TrySnapshot()
    {
        if (_waiting || !_status.IsPhoneReady || _snapshots.IsRunning || !_profile.Exists || Paused?.Invoke() == true) return;
        var now = DateTime.Now;
        if (_day != now.Date) { _day = now.Date; _tries = 0; }
        if (_tries >= TriesPerDay || now - _lastTry < RetryAfter) return;

        string? kind;
        HashSet<string> linked;
        try
        {
            using var store = _profile.Open();
            kind = ProfileSettings.Schedule(store).AutoSnapshots ? Schedule.AutomaticKind(now, store.Snapshots()) : null;
            linked = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).Select(d => d.Udid!).ToHashSet();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Couldn't check whether an automatic snapshot is due.", e);
            return;
        }
        if (kind is null) return;

        // Over Wi-Fi the phone naps, and the status can be a moment behind: wait for it here, quietly. If it doesn't
        // come back it left, which isn't a failed try; the next time it connects starts over.
        _waiting = true;
        try
        {
            if (await Task.Run(() => new PhoneFinder().Find(linked, PhoneFinder.WifiPatience)) is null) return;
        }
        finally { _waiting = false; }
        if (_snapshots.IsRunning || Paused?.Invoke() == true) return;

        _tries++;
        _lastTry = now;
        AppLog.Info($"The linked iPhone is connected: taking an automatic snapshot ({kind}, try {_tries}).");
        bool saved = await _snapshots.RunAutomatic(kind);
        if (saved)
        {
            if (kind == SnapshotKinds.StartOfYear)
                Notify?.Invoke($"Your {now.Year} has started", "Rewound took this year's start-of-year snapshot: your Rewind counts from here.", Page.Snapshots);
        }
        else if (_tries >= TriesPerDay)
        {
            Notify?.Invoke("The automatic snapshot didn't work",
                $"{_snapshots.BannerText} Rewound tries again tomorrow, or take one on the Snapshots page.", Page.Snapshots);
        }
    }

    void CheckReminders()
    {
        if (Notify is not { } notify || !_profile.Exists) return;
        var now = DateTime.Now;
        Reminder? due;
        try
        {
            using var store = _profile.Open();
            due = Schedule.DueReminder(now, store.Snapshots(), ProfileSettings.Schedule(store));
            if (due is { } given) ProfileSettings.SetReminded(store, given, now.Year);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Couldn't check the reminders.", e);
            return;
        }

        if (due == Reminder.StartOfYear)
            notify("Time for your start-of-year snapshot", "Connect your iPhone and take a snapshot: this year's Rewind counts from it.", Page.Snapshots);
        else if (due == Reminder.Rewind)
            notify($"Your {now.Year} is ready to rewind", "Your top songs, artists and more, from this year's snapshots.", Page.Rewind);
    }
}
