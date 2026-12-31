using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Library;
using Rewound.Core.Playlists;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>One Rewound playlist: a card on the Playlists page.</summary>
public sealed partial class PlaylistCard : ObservableObject
{
    const int Preview = 5;
    readonly RewoundPlaylistPlan _plan;
    readonly Action<RewoundPlaylistKind, bool> _setOn;
    readonly Action<RewoundPlaylistKind> _recreate;
    bool _loading = true;

    public PlaylistCard(RewoundPlaylistPlan plan, Action<RewoundPlaylistKind, bool> setOn, Action<RewoundPlaylistKind> recreate)
    {
        _plan = plan;
        _setOn = setOn;
        _recreate = recreate;
        IsOn = plan.On;
        foreach (var s in plan.Songs.Take(Preview)) Shown.Add(s.Display);
        _loading = false;
    }

    public string Name => _plan.Name;
    public string About => _plan.About;
    public ObservableCollection<string> Shown { get; } = [];
    public bool HasMore => Shown.Count < _plan.Songs.Count;
    public string MoreText => $"Show all {_plan.Songs.Count}";
    public string CountText => _plan.Songs.Count switch { 0 => "No songs yet", 1 => "1 song", var n => $"{n} songs" };

    [ObservableProperty] public partial bool IsOn { get; set; }

    /// <summary>Empty (no pill) when the switch or the song count already says it.</summary>
    public string StatusText => !IsOn ? ""
        : _plan.IsStopped ? (_plan.Row!.Stopped == "renamed" ? "Renamed in iTunes" : "Deleted in iTunes")
        : _plan.IsMade ? $"In iTunes{(_plan.Row!.UpdatedAt is { } at ? $", updated {at.LocalDateTime:MM/dd/yyyy}" : "")}"
        : _plan.Songs.Count == 0 ? ""
        : "Not made yet";
    public bool HasStatus => StatusText.Length > 0;

    public string Tone => !IsOn ? "info" : _plan.IsStopped ? "warn" : _plan.IsMade ? "good" : "info";

    public bool CanRecreate => IsOn && _plan.IsStopped;
    public string StoppedText => _plan.Row?.Stopped == "renamed"
        ? "You renamed this playlist in iTunes, so Rewound leaves it alone. Recreate makes a new one next time you update."
        : "You deleted this playlist in iTunes, so Rewound doesn't make it again. Recreate makes it next time you update.";

    public bool HasMissing => _plan.NotInITunes.Count > 0;
    public string MissingText => _plan.NotInITunes.Count == 1
        ? $"Left out because iTunes doesn't have it: {_plan.NotInITunes[0].Display}."
        : $"{_plan.NotInITunes.Count} songs are left out because iTunes doesn't have them: {string.Join(", ", _plan.NotInITunes.Take(3).Select(s => s.Display))}{(_plan.NotInITunes.Count > 3 ? ", …" : "")}.";

    partial void OnIsOnChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(Tone));
        OnPropertyChanged(nameof(CanRecreate));
        if (!_loading) _setOn(_plan.Kind, value);
    }

    [RelayCommand]
    void ShowAll()
    {
        foreach (var s in _plan.Songs.Skip(Shown.Count)) Shown.Add(s.Display);
        OnPropertyChanged(nameof(HasMore));
    }

    [RelayCommand] void Recreate() => _recreate(_plan.Kind);
}

/// <summary>A song on the "Songs a sync took out" card.</summary>
public sealed partial class DroppedLine(DroppedSong dropped, Action<DroppedSong> ignore)
{
    public string Name => dropped.Song.Display;
    public string Detail => $"{dropped.Playlist} · gone since {dropped.GoneBy.TakenAt.LocalDateTime:MM/dd/yyyy}";

    [RelayCommand] void Ignore() => ignore(dropped);
}

/// <summary>
/// Rewound playlists (SPEC §7): shows what each playlist would hold from this year's Rewind, and makes or refreshes
/// them in iTunes: a dry run in iTunes first, then only with your OK.
///
/// The page also lists songs a sync took out of the user's own playlists (SPEC §9), and puts them back the same way.
/// That only adds the listed songs; otherwise only Rewound's own playlists are changed.
/// </summary>
public sealed partial class PlaylistsViewModel : JobViewModel
{
    readonly Profile _profile;
    int _loads, _droppedLoads;
    bool _puttingBack;

    public PlaylistsViewModel(Profile profile, Dialogs dialogs) : base(dialogs)
    {
        _profile = profile;
        Finished += (_, _) => _ = Load();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsRunning)) PutBackCommand.NotifyCanExecuteChanged();
        };
    }

    public override string Title => "Playlists";
    public override string RunText => "Update my playlists";
    public override string BusyText => _puttingBack ? "Putting songs back" : "Updating playlists";

    public ObservableCollection<PlaylistCard> Cards { get; } = [];
    [ObservableProperty] public partial bool HasPlans { get; set; }
    [ObservableProperty] public partial bool IsFrozen { get; set; }
    [ObservableProperty] public partial string YearText { get; set; } = "";
    [ObservableProperty] public partial string FromText { get; set; } = "";
    [ObservableProperty] public partial string EmptyText { get; set; } = "Loading…";

    public ObservableCollection<DroppedLine> Dropped { get; } = [];
    [ObservableProperty] public partial bool HasDropped { get; set; }
    [ObservableProperty] public partial string DroppedCountText { get; set; } = "";

    public override void Shown() { if (!IsRunning) _ = Load(); }

    /// <summary>This year's Rewind, the plan for each playlist, and whether the year is finalized (frozen).</summary>
    (WrappedReport Report, List<RewoundPlaylistPlan> Plans, bool Frozen)? Read()
    {
        using var store = _profile.Open();
        var snapshots = store.Snapshots();
        if (snapshots.Count == 0) return null;
        int year = snapshots[^1].TakenAt.LocalDateTime.Year;
        var report = new WrappedBuilder(store).Build(new WrappedOptions { Year = year, CountSource = ProfileSettings.CountSource(store), IncludeStreaming = false });
        return (report, RewoundPlaylists.Plan(store, report), store.FinalizedReport(year) != null);
    }

    async Task Load()
    {
        _ = LoadDropped();
        int load = ++_loads;
        (WrappedReport Report, List<RewoundPlaylistPlan> Plans, bool Frozen)? found = null;
        string problem = "";
        try { found = _profile.Exists ? await Task.Run(Read) : null; }
        catch (InvalidOperationException e) { problem = e.Message; }
        catch (Exception e)
        {
            AppLog.Error("Couldn't work out the Rewound playlists.", e);
            problem = "Rewound couldn't work out your playlists; see the log.";
        }
        if (load != _loads) return;

        Cards.Clear();
        HasPlans = found != null;
        if (found is not { } f)
        {
            EmptyText = problem.Length > 0 ? problem : "Take a snapshot first: the playlists are made from your Rewind.";
            return;
        }
        IsFrozen = f.Frozen;
        YearText = $"Your {f.Report.Year} playlists";
        FromText = $"From your Rewind as of {f.Report.Period.EndSnapshotAt.LocalDateTime:MM/dd/yyyy}. " +
                   "Each one is a regular playlist in a \"Rewound\" folder in iTunes.";
        foreach (var p in f.Plans) Cards.Add(new PlaylistCard(p, SetOn, Recreate));
    }

    void SetOn(RewoundPlaylistKind kind, bool on) => _ = Task.Run(() =>
    {
        using var store = _profile.Open();
        RewoundPlaylists.SetOn(store, kind, on);
    });

    async void Recreate(RewoundPlaylistKind kind)
    {
        try
        {
            await Task.Run(() =>
            {
                using var store = _profile.Open();
                var year = store.Snapshots()[^1].TakenAt.LocalDateTime.Year;
                RewoundPlaylists.Recreate(store, kind, year);
            });
            await Load();
        }
        catch (Exception e) { AppLog.Error("Couldn't recreate a Rewound playlist.", e); }
    }

    // ------------------------------------------------------------------ songs a sync took out

    List<DroppedSong> FindDropped()
    {
        using var store = _profile.Open();
        return DroppedSongs.Find(store);
    }

    async Task LoadDropped()
    {
        int load = ++_droppedLoads;
        List<DroppedSong> found = [];
        try { if (_profile.Exists) found = await Task.Run(FindDropped); }
        catch (Exception e) { AppLog.Error("Couldn't look for songs a sync dropped.", e); }
        if (load != _droppedLoads) return;
        Dropped.Clear();
        foreach (var d in found) Dropped.Add(new DroppedLine(d, Ignore));
        HasDropped = found.Count > 0;
        DroppedCountText = Count(found.Count, "song");
    }

    /// <summary>The user took it out on purpose: don't list it again.</summary>
    async void Ignore(DroppedSong song)
    {
        if (IsRunning) return;
        try
        {
            await Task.Run(() => Handle([song]));
            await LoadDropped();
        }
        catch (Exception e) { AppLog.Error("Couldn't ignore a song a sync dropped.", e); }
    }

    void Handle(IEnumerable<DroppedSong> songs)
    {
        using var store = _profile.Open();
        DroppedSongs.Handle(store, songs);
    }

    /// <summary>Put the listed songs back in their iTunes playlists: a dry run in iTunes, then, if you agree, the real thing.</summary>
    [RelayCommand(CanExecute = nameof(CanPutBack))]
    async Task PutBack()
    {
        _puttingBack = true;
        try { await Run(); }
        finally { _puttingBack = false; }
    }

    bool CanPutBack() => !IsRunning;

    async Task<string> PutSongsBack(CancellationToken cancel)
    {
        SetSteps(2);
        Step("Checking in iTunes (dry run)");
        if (!ITunesComReader.IsITunesRunning()) throw new InvalidOperationException("Open iTunes first, then try again.");
        var songs = await Task.Run(FindDropped, cancel);
        if (songs.Count == 0) return "There are no songs to put back. Nothing was changed.";

        var dry = await Sta.Run(() => ITunesSongRestorer.Restore(songs, apply: false, cancel: cancel));
        foreach (var r in dry) LogRestore("Dry run", r);
        await Task.Run(() => Handle(dry.Where(r => r.IsBack).Select(r => r.Song)));
        var ready = dry.Where(r => r.Outcome == RestoreOutcome.WouldAdd).Select(r => r.Song).ToList();
        if (ready.Count == 0)
        {
            SummaryText = "Nothing was changed.";
            return dry.All(r => r.IsBack)
                ? "iTunes already has these songs in their playlists. Nothing was changed."
                : "iTunes can't take these songs right now; see the Results. Nothing was changed.";
        }

        cancel.ThrowIfCancellationRequested();
        StepProgress(1, 1);
        Detail("Dry run done. Waiting for your OK.");
        string them = ready.Count == 1 ? "it" : "them";
        if (!await Dialogs.Ask($"Put {Count(ready.Count, "song")} back?",
                $"The dry run checked {(ready.Count == 1 ? "it" : "each one")} in iTunes. Rewound will add {them} to the end of " +
                $"{DroppedSongs.PlaylistNames(ready)} in iTunes. Nothing is taken out, and nothing else in iTunes is changed.",
                "Put back", "Not now"))
        {
            SummaryText = "Nothing was changed.";
            return "Dry run only: nothing was changed.";
        }

        Step("Putting songs back");
        var applied = await Sta.Run(() => ITunesSongRestorer.Restore(ready, apply: true, progress: StepProgress));
        await Task.Run(() => Handle(applied.Where(r => r.IsBack).Select(r => r.Song)));
        foreach (var r in applied) LogRestore("Playlists", r);
        int added = applied.Count(r => r.Outcome == RestoreOutcome.Added), problems = applied.Count(r => !r.Ok);
        AppLog.Info($"Put back {added} songs a sync dropped from playlists; {problems} with problems.");
        SummaryText = "Sync your iPhone in iTunes to get them back on your phone.";
        return $"Put back {Count(added, "song")}." + (problems > 0 ? " Some didn't go through; see the Results." : " Now sync your iPhone in iTunes.");
    }

    void LogRestore(string action, RestoreResult r)
    {
        string name = $"{r.Song.Playlist}: {r.Song.Song.Display}";
        switch (r.Outcome)
        {
            case RestoreOutcome.WouldAdd: Log(action, $"{name}: would be added.", "Ready"); break;
            case RestoreOutcome.Added: Log(action, $"{name}: added."); break;
            case RestoreOutcome.AlreadyThere: Log(action, $"{name}: already there.", "Up to date", "info"); break;
            default: Log(action, $"{name}: {r.Detail}", "Skipped", "warn"); break;
        }
    }

    // ------------------------------------------------------------------ updating

    protected override async Task<string> Execute(CancellationToken cancel)
    {
        if (_puttingBack) return await PutSongsBack(cancel);
        SetSteps(2);
        Step("Checking in iTunes (dry run)");
        if (!ITunesComReader.IsITunesRunning()) throw new InvalidOperationException("Open iTunes first, then try again.");
        var (report, plans, frozen, folderPid) = await Task.Run(() =>
        {
            var f = Read() ?? throw new InvalidOperationException("Take a snapshot first: the playlists are made from your Rewind.");
            using var store = _profile.Open();
            return (f.Report, f.Plans, f.Frozen, RewoundPlaylists.FolderPid(store));
        }, cancel);
        if (frozen) return $"{report.Year} is finalized, so its playlists stay as they are. Nothing was changed.";
        var work = plans.Where(p => p.On && !p.IsStopped).ToList();
        if (work.Count == 0) return "Every playlist is switched off or stopped. Nothing was changed.";

        var dry = await Sta.Run(() => ITunesRewoundPlaylistWriter.Write(work, folderPid, apply: false, cancel: cancel));
        await Task.Run(() => Record(dry, folderPid: null));
        foreach (var r in dry.Results) LogResult("Dry run", r);
        RewoundPlaylists.LogProblems(dry);

        var ready = dry.Results.Where(r => r.Outcome is RewoundPlaylistOutcome.Created or RewoundPlaylistOutcome.Updated).ToList();
        if (ready.Count == 0)
        {
            SummaryText = "Nothing was changed.";
            return dry.Results.All(r => r.Outcome is RewoundPlaylistOutcome.UpToDate or RewoundPlaylistOutcome.Empty)
                ? "Your playlists are already up to date. Nothing was changed."
                : "Nothing needed changing that Rewound can change; see the Results. Nothing was changed.";
        }

        int create = ready.Count(r => r.Outcome == RewoundPlaylistOutcome.Created), refresh = ready.Count - create;
        var parts = new List<string>();
        if (create > 0) parts.Add($"make {Count(create, "playlist")} in a \"Rewound\" folder");
        if (refresh > 0) parts.Add($"refresh {Count(refresh, "playlist")}");
        cancel.ThrowIfCancellationRequested();
        StepProgress(1, 1);
        Detail("Dry run done. Waiting for your OK.");
        if (!await Dialogs.Ask("Update your Rewound playlists?",
                $"The dry run checked each one in iTunes. Rewound will {string.Join(" and ", parts)}. It only changes its own " +
                "playlists: no other playlist, and no song in your library, is touched.",
                "Update playlists", "Not now"))
        {
            SummaryText = "Nothing was changed.";
            return "Dry run only: nothing was changed.";
        }

        Step("Updating playlists");
        var readyPlans = ready.Select(r => r.Plan).ToList();
        var applied = await Sta.Run(() => ITunesRewoundPlaylistWriter.Write(readyPlans, folderPid, apply: true, progress: StepProgress));
        await Task.Run(() => Record(applied, applied.FolderPid));
        foreach (var r in applied.Results) LogResult("Playlists", r);
        RewoundPlaylists.LogProblems(applied);
        if (applied.MadeFolder) Log("Playlists", "Made a \"Rewound\" folder in iTunes for them.");

        int made = applied.Results.Count(r => r.Outcome == RewoundPlaylistOutcome.Created);
        int refreshed = applied.Results.Count(r => r.Outcome == RewoundPlaylistOutcome.Updated);
        int problems = applied.Results.Count(r => !r.Ok);
        AppLog.Info($"Rewound playlists {report.Year}: {made} made, {refreshed} refreshed, {problems} with problems.");
        SummaryText = "Sync your iPhone in iTunes to get them on your phone.";
        var done = new List<string>();
        if (made > 0) done.Add($"made {Count(made, "playlist")}");
        if (refreshed > 0) done.Add($"refreshed {Count(refreshed, "playlist")}");
        return (done.Count > 0 ? $"Rewound {string.Join(" and ", done)}." : "Nothing needed changing.") +
               (problems > 0 ? " Some songs or playlists didn't go through; see the Results." : " Now sync your iPhone in iTunes.");
    }

    void Record(RewoundPlaylistWrite write, string? folderPid)
    {
        using var store = _profile.Open();
        var now = DateTimeOffset.Now;
        foreach (var r in write.Results) RewoundPlaylists.Record(store, r, now);
        if (folderPid != null) RewoundPlaylists.SetFolderPid(store, folderPid);
    }

    void LogResult(string action, RewoundPlaylistResult r)
    {
        string name = r.Plan.Name;
        switch (r.Outcome)
        {
            case RewoundPlaylistOutcome.Created:
                Log(action, $"{name}: {(r.DryRun ? "would be made" : "made")} with {Count(r.Added, "song")}.{(r.Detail is { } d ? $" {d}" : "")}",
                    r.DryRun ? "Ready" : "Done");
                break;
            case RewoundPlaylistOutcome.Updated:
                Log(action, $"{name}: {(r.DryRun ? "would get" : "got")} {Count(r.Added, "new song")}, {r.Removed} out.", r.DryRun ? "Ready" : "Done");
                break;
            case RewoundPlaylistOutcome.UpToDate:
                Log(action, $"{name}: already up to date.", "Up to date", "info");
                break;
            case RewoundPlaylistOutcome.Empty:
                Log(action, $"{name}: {r.Detail}", "Skipped", "info");
                break;
            default:
                Log(action, $"{name}: {r.Detail}", "Skipped", "warn");
                break;
        }
        foreach (var (song, problem) in r.Problems) Log(action, $"{name}: {song.Display}: {problem}", "Skipped", "warn");
    }

    static string Count(int n, string noun) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";
}
