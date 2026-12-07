using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>A number on Home: "1,716" over "plays".</summary>
public sealed record Stat(string Value, string Label, string? Tip = null);

/// <summary>A song or artist in a short list on Home.</summary>
public sealed record TopItem(int Rank, string Title, string Subtitle, string PlaysText);

/// <summary>Home: this year so far (from the same numbers as the Rewind), and the way to take a snapshot.</summary>
public sealed partial class HomeViewModel(Profile profile, StatusMonitor status, Action takeSnapshot) : PageViewModel
{
    int _loads;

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

    [RelayCommand] void TakeSnapshot() => takeSnapshot();

    async Task Load()
    {
        int load = ++_loads;
        int hour = DateTime.Now.Hour;
        IsLoading = true;
        try
        {
            var (name, snapshots, report) = await Task.Run(() =>
            {
                using var store = profile.Open();
                var all = store.Snapshots();
                WrappedReport? r = all.Count == 0 ? null : new WrappedBuilder(store).Build(new WrappedOptions
                {
                    Year = DateTime.Now.Year,
                    CountSource = ProfileSettings.CountSource(store),
                });
                return (ProfileSettings.Name(store), all.Count, r);
            });
            if (load != _loads) return;   // a newer load started meanwhile

            string part = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
            Greeting = name is null ? $"{part}" : $"{part}, {name}";
            SnapshotCount = snapshots == 1 ? "1 snapshot so far" : $"{snapshots:N0} snapshots so far";
            Show(report);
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
        YearCaption = firstYear
            ? $"Rewound started counting this year, so these are the songs you added in {r.Year}. Older favorites are in your Rewind."
            : $"From {r.Period.From.LocalDateTime:MM/dd/yyyy} to {r.Period.To.LocalDateTime:MM/dd/yyyy}.";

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
