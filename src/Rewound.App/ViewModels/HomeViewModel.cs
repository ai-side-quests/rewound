using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>A number on Home: "1,716" over "plays".</summary>
public sealed record Stat(string Value, string Label, string? Tip = null);

/// <summary>A song or artist in a short list on Home.</summary>
public sealed record TopItem(int Rank, string Title, string Subtitle, string PlaysText);

/// <summary>
/// Home: this year so far (from the same numbers as the Rewind), the way to take a snapshot, and the reminders
/// (SPEC §5) as a banner: the start-of-year snapshot in the first week of January, and "ready to rewind".
/// </summary>
public sealed partial class HomeViewModel(Profile profile, StatusMonitor status, Action takeSnapshot, Action openRewind) : PageViewModel
{
    int _loads;
    Reminder? _reminder;
    bool _startOfYearDismissed;

    public override string Title => "Home";
    public StatusMonitor Status { get; } = status;

    [ObservableProperty] public partial string Greeting { get; set; } = "Welcome";
    [ObservableProperty] public partial string YearTitle { get; set; } = "";
    [ObservableProperty] public partial string YearCaption { get; set; } = "";
    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial bool HasYear { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    [ObservableProperty] public partial string SnapshotCount { get; set; } = "";

    public ObservableCollection<Stat> Stats { get; } = [];
    public ObservableCollection<TopItem> TopSongs { get; } = [];
    public ObservableCollection<TopItem> TopArtists { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];

    public override void Shown() => _ = Load();

    [ObservableProperty] public partial string ReminderTitle { get; set; } = "";
    [ObservableProperty] public partial string ReminderText { get; set; } = "";
    [ObservableProperty] public partial string ReminderAction { get; set; } = "";
    [ObservableProperty] public partial bool HasReminder { get; set; }

    [RelayCommand] void TakeSnapshot() => takeSnapshot();

    [RelayCommand]
    void FollowReminder()
    {
        if (_reminder == Reminder.Rewind) openRewind();
        else takeSnapshot();
    }

    /// <summary>Hides the banner: "ready to rewind" until next year, the start-of-year one until Rewound restarts.</summary>
    [RelayCommand]
    void DismissReminder()
    {
        if (_reminder == Reminder.Rewind)
        {
            try
            {
                using var store = profile.Open();
                store.SetSetting(ProfileSettings.RewindBannerDismissedKey, DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                AppLog.Error("Couldn't save that the reminder was dismissed.", e);
            }
        }
        else _startOfYearDismissed = true;
        ShowReminder(null);
    }

    void ShowReminder(Reminder? reminder)
    {
        if (reminder == Reminder.StartOfYear && _startOfYearDismissed) reminder = null;
        _reminder = reminder;
        HasReminder = reminder != null;
        int year = DateTime.Now.Year;
        (ReminderTitle, ReminderText, ReminderAction) = reminder switch
        {
            Reminder.StartOfYear => ("Time for your start-of-year snapshot",
                $"Your {year} Rewind counts from the first snapshot of the year. Connect your iPhone and take one this week.", "Take a snapshot"),
            Reminder.Rewind => ($"Your {year} is ready to rewind", "Your top songs, artists and more, from this year's snapshots.", "Open your Rewind"),
            _ => ("", "", ""),
        };
    }

    async Task Load()
    {
        int load = ++_loads;
        int hour = DateTime.Now.Hour;
        IsLoading = true;
        try
        {
            var now = DateTime.Now;
            var (name, snapshots, report, reminder) = await Task.Run(() =>
            {
                using var store = profile.Open();
                var all = store.Snapshots();
                // The banner doesn't care whether a notification was given: it stays until it's done or dismissed.
                var schedule = ProfileSettings.Schedule(store) with
                {
                    RemindedStartOfYear = 0,
                    RemindedRewind = ProfileSettings.Int(store, ProfileSettings.RewindBannerDismissedKey) ?? 0,
                };
                var due = Schedule.DueReminder(now, all, schedule);
                WrappedReport? r = all.Count == 0 ? null : new WrappedBuilder(store).Build(new WrappedOptions
                {
                    Year = DateTime.Now.Year,
                    CountSource = ProfileSettings.CountSource(store),
                });
                return (ProfileSettings.Name(store), all.Count, r, due);
            });
            if (load != _loads) return;   // a newer load started meanwhile

            string part = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
            Greeting = name is null ? $"{part}" : $"{part}, {name}";
            SnapshotCount = snapshots == 1 ? "1 snapshot so far" : $"{snapshots:N0} snapshots so far";
            Show(report);
            ShowReminder(reminder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Home couldn't load this year's numbers.", e);
            Show(null);
        }
        finally
        {
            if (load == _loads) IsLoading = false;
        }
    }

    void Show(WrappedReport? r)
    {
        Stats.Clear(); TopSongs.Clear(); TopArtists.Clear(); Notes.Clear();
        HasYear = r != null;
        IsEmpty = r is null;
        if (r is null) return;

        bool firstYear = r.Mode == "firstYear";
        YearTitle = $"Your {r.Year} so far";
        string streamed = string.Join(" and ", r.Streaming.Select(s => s.Service));
        YearCaption = firstYear
            ? $"Rewound started counting this year, so these are the songs you added in {r.Year}{(streamed.Length > 0 ? $", plus your {streamed} listening" : "")}. Older favorites are in your Rewind."
            : $"From {r.Period.From.LocalDateTime:MM/dd/yyyy} to {r.Period.To.LocalDateTime:MM/dd/yyyy}{(streamed.Length > 0 ? $", with your {streamed} listening" : "")}.";

        Stats.Add(new Stat($"{r.Totals.Minutes:N0}", "minutes", $"{r.Totals.Hours:N0} hours"));
        Stats.Add(new Stat($"{r.Totals.Plays:N0}", "plays"));
        Stats.Add(new Stat($"{r.Totals.Songs:N0}", r.Totals.Songs == 1 ? "song" : "songs"));
        Stats.Add(new Stat($"{r.Totals.Artists:N0}", r.Totals.Artists == 1 ? "artist" : "artists"));

        // Exact counts only: in a first year, the "all-time" lists belong on the Rewind's own page.
        foreach (var s in r.TopSongs.Take(5)) TopSongs.Add(new TopItem(s.Rank, s.Title, s.Subtitle, Plays(s.Plays)));
        foreach (var a in r.TopArtists.Take(5)) TopArtists.Add(new TopItem(a.Rank, a.Title, a.Subtitle, Plays(a.Plays)));
        if (r.TopListsFrom == "allTime")
            Notes.Add("Fewer than 10 songs were added this year, so the top lists show all-time plays.");
    }

    static string Plays(int n) => n == 1 ? "1 play" : $"{n:N0} plays";
}
