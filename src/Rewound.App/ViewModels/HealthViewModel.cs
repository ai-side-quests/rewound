using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Health;
using Rewound.Core.Library;
using Rewound.Core.Sync;

namespace Rewound.App.ViewModels;

/// <summary>One song in a health group.</summary>
public sealed partial class HealthItem(HealthIssue issue)
{
    public HealthIssue Issue { get; } = issue;
    public string Name => $"{(Issue.Artist.Length > 0 ? Issue.Artist : "No artist")} – {Issue.Title}";
    public string PlaysText => Issue.Plays switch { 0 => "", 1 => "1 play", var n => $"{n:N0} plays" };
    public string Detail => Issue.Detail;
    public string? Path => Issue.Path;
    public bool HasPath => Issue.Path != null;
    /// <summary>Only a file that's there can be shown in its folder.</summary>
    public bool CanReveal => Issue.Path != null && Issue.Kind != HealthIssueKind.MissingFile;

    [RelayCommand] void Reveal() { if (Issue.Path != null) Shell.Reveal(Issue.Path); }
}

/// <summary>A song on the "Plays iTunes can't see" card: the raise it would get, or why it's held back.</summary>
public sealed record PlayLine(string Name, string Detail, string Tone);

/// <summary>All the songs with one kind of problem: a card on the page.</summary>
public sealed partial class HealthGroup : ObservableObject
{
    const int Preview = 8;
    readonly IReadOnlyList<HealthItem> _all;

    public HealthGroup(HealthIssueKind kind, IEnumerable<HealthIssue> issues)
    {
        Kind = kind;
        _all = issues.Select(i => new HealthItem(i)).ToList();
        foreach (var i in _all.Take(Preview)) Shown.Add(i);
    }

    public HealthIssueKind Kind { get; }
    public string Title => HealthText.Title(Kind);
    public string Advice => HealthText.Advice(Kind);
    public string Tone => Kind is HealthIssueKind.DamagedMp3 or HealthIssueKind.MissingFile or HealthIssueKind.PhoneCantPlay ? "bad"
                        : Kind is HealthIssueKind.CloudOnly ? "warn" : "info";
    public string CountText => $"{_all.Count:N0} song{(_all.Count == 1 ? "" : "s")}";
    public ObservableCollection<HealthItem> Shown { get; } = [];
    public bool HasMore => Shown.Count < _all.Count;
    /// <summary>A fix for the whole group (damaged MP3s: Repair), or null.</summary>
    public IRelayCommand? Action { get; init; }
    public string ActionText { get; init; } = "";
    public bool HasAction => Action != null;
    public string MoreText => $"Show all {_all.Count:N0}";

    [RelayCommand]
    void ShowAll()
    {
        foreach (var i in _all.Skip(Shown.Count)) Shown.Add(i);
        OnPropertyChanged(nameof(HasMore));
    }
}

public static class HealthText
{
    public static string Title(HealthIssueKind kind) => kind switch
    {
        HealthIssueKind.DamagedMp3 => "Damaged MP3s",
        HealthIssueKind.MissingFile => "Missing files",
        HealthIssueKind.PhoneCantPlay => "Songs your iPhone can't play",
        HealthIssueKind.CloudOnly => "Purchases not downloaded",
        _ => "Missing details",
    };

    public static string Advice(HealthIssueKind kind) => kind switch
    {
        HealthIssueKind.DamagedMp3 =>
            "These files have junk between their tags and the music, so your iPhone may skip them or call them damaged. " +
            "Repair cuts the junk out without re-encoding and replaces each file where it is, so iTunes keeps its plays and " +
            "playlists. Each original is kept next to it as a .bak.",
        HealthIssueKind.MissingFile =>
            "iTunes shows these with a \"!\" because their files moved or were deleted. Find the file and choose Locate in " +
            "iTunes, or delete the entry if you no longer have it.",
        HealthIssueKind.PhoneCantPlay =>
            "These show on your iPhone but have no file there. If iTunes has a copy, sync again; if not, the song may have " +
            "been removed from the store, so look for another version.",
        HealthIssueKind.CloudOnly =>
            "iTunes knows about these purchases but hasn't downloaded them, so they can't sync and their plays can't be " +
            "updated. In iTunes, click each one's download button.",
        _ =>
            "Songs without an artist or genre make your Rewind's top lists less accurate. Fix them in iTunes: select the " +
            "song and choose Song Info (Ctrl+I).",
    };
}

/// <summary>
/// Library health (SPEC §10): check iTunes and the phone's last copy for songs that won't play or are missing details,
/// and show the last check's results. Checking only reads; nothing is changed.
///
/// The page also shows plays iTunes can't see (SPEC §9): songs whose iPhone copy isn't linked to the iTunes one, so
/// iTunes' sync never collects their plays. Raising their counts is a dry run first, then only with your OK.
/// </summary>
public sealed partial class HealthViewModel : JobViewModel
{
    // Most urgent first: files that won't play, then ones that can't sync, then tidying.
    static readonly HealthIssueKind[] Order =
    [
        HealthIssueKind.DamagedMp3, HealthIssueKind.MissingFile, HealthIssueKind.PhoneCantPlay,
        HealthIssueKind.CloudOnly, HealthIssueKind.MissingDetails,
    ];

    const int PlaysPreview = 8;

    readonly Profile _profile;
    bool _repairing, _pushing;
    int _playsLoad;
    /// <summary>Counts raised this run, by iTunes ID: the snapshot still has the old ones until the next is taken.</summary>
    readonly Dictionary<string, int> _raised = new(StringComparer.OrdinalIgnoreCase);

    public HealthViewModel(Profile profile, Dialogs dialogs) : base(dialogs)
    {
        _profile = profile;
        Finished += (_, _) => Load();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsRunning)) return;
            RepairCommand.NotifyCanExecuteChanged();
            PushPlaysCommand.NotifyCanExecuteChanged();
        };
    }

    public override string Title => "Library health";
    public override string RunText => "Check my library";
    public override string BusyText => _repairing ? "Repairing MP3s" : _pushing ? "Raising play counts" : "Checking your library";

    public ObservableCollection<HealthGroup> Groups { get; } = [];
    [ObservableProperty] public partial bool HasReport { get; set; }
    [ObservableProperty] public partial bool IsHealthy { get; set; }
    [ObservableProperty] public partial string CheckedText { get; set; } = "";
    [ObservableProperty] public partial string CoverageText { get; set; } = "";

    public ObservableCollection<PlayLine> PlayLines { get; } = [];
    [ObservableProperty] public partial bool HasPlays { get; set; }
    [ObservableProperty] public partial bool CanRaisePlays { get; set; }
    [ObservableProperty] public partial string PlaysCountText { get; set; } = "";
    [ObservableProperty] public partial string PlaysTone { get; set; } = "warn";
    [ObservableProperty] public partial string PlaysAdvice { get; set; } = "";
    [ObservableProperty] public partial string PlaysMore { get; set; } = "";
    public bool HasPlaysMore => PlaysMore.Length > 0;
    partial void OnPlaysMoreChanged(string value) => OnPropertyChanged(nameof(HasPlaysMore));
    partial void OnCanRaisePlaysChanged(bool value) => PushPlaysCommand.NotifyCanExecuteChanged();

    public override void Shown() { if (!IsRunning) Load(); }

    /// <summary>Wi-Fi sync is on with no Bonjour, so iTunes waits about 5 minutes at every start (NOTES §6).</summary>
    [ObservableProperty] public partial bool ITunesSlowToOpen { get; set; }
    public string SlowStartTitle => SetupChecks.SlowStartTitle;
    public string SlowStartAdvice => SetupChecks.SlowStartAdvice;
    [RelayCommand] static void GetBonjour() => Shell.Open(SetupChecks.BonjourDownload);

    void Load()
    {
        ITunesSlowToOpen = WifiSyncCheck.SlowStartDevices() > 0;
        _ = LoadPlays();
        Groups.Clear();
        var report = HealthReport.Load(_profile.DataFolder);
        HasReport = report != null;
        if (report is null) return;
        foreach (var kind in Order)
            if (report.Count(kind) > 0)
                Groups.Add(kind == HealthIssueKind.DamagedMp3
                    ? new HealthGroup(kind, report.Of(kind)) { Action = RepairCommand, ActionText = "Repair these files…" }
                    : new HealthGroup(kind, report.Of(kind)));
        IsHealthy = Groups.Count == 0;
        CheckedText = $"Last checked {report.ScannedAt.LocalDateTime:MM/dd/yyyy} at {report.ScannedAt.LocalDateTime:h:mm tt}";
        var parts = new List<string>();
        if (report.ITunesSongs > 0) parts.Add($"{report.ITunesSongs:N0} songs in iTunes ({report.Mp3sChecked:N0} MP3 files opened)");
        if (report.PhonePulledAt is { } at) parts.Add($"{report.PhoneSongs:N0} on your iPhone as of {at.LocalDateTime:MM/dd/yyyy}");
        CoverageText = parts.Count > 0 ? $"Checked {string.Join(" and ", parts)}." : "";
    }

    /// <summary>Works out the play-count push from the latest snapshot, in the background (it reads the phone's copy).</summary>
    async Task LoadPlays()
    {
        int load = ++_playsLoad;
        PlayPushPlan? plan = null;
        try
        {
            plan = await Task.Run(() =>
            {
                using var store = _profile.Open();
                return PlayPushPlanner.Plan(store);
            });
        }
        catch (InvalidOperationException) { /* no snapshot with both sides yet, or its phone copy is gone: no card */ }
        catch (Exception e) { AppLog.Error("Couldn't work out the plays iTunes can't see.", e); }
        if (load != _playsLoad) return;

        PlayLines.Clear();
        var items = plan?.Items.Where(i => !(_raised.TryGetValue(i.ITunesPid, out int now) && now >= i.PhonePlays)).ToList() ?? [];
        var held = plan?.Held ?? [];
        HasPlays = items.Count > 0 || held.Count > 0;
        CanRaisePlays = items.Count > 0;
        PlaysMore = "";
        if (plan is null || !HasPlays) return;

        foreach (var i in items.Take(PlaysPreview))
            PlayLines.Add(new PlayLine(SongName(i.Artist, i.Title), $"iTunes {i.ITunesPlays:N0} → {i.PhonePlays:N0}", "good"));
        foreach (var h in held.Take(Math.Max(0, PlaysPreview - PlayLines.Count)))
            PlayLines.Add(new PlayLine(SongName(h.Artist, h.Title), $"Held back: {h.Reason}", "warn"));
        int rest = items.Count + held.Count - PlayLines.Count;
        if (rest > 0) PlaysMore = $"And {rest:N0} more.";
        PlaysTone = items.Count > 0 ? "warn" : "info";
        PlaysCountText = Count(items.Count + held.Count, "song");
        PlaysAdvice =
            "Your iPhone has more plays for these songs than iTunes does. Their iPhone copy isn't linked to the one in iTunes " +
            "(bought on the iPhone, bought again, or added again), so iTunes' sync never brings their plays over. Raising them " +
            "makes iTunes' counts and smart playlists match your iPhone; counts only go up. " +
            $"As of your snapshot of {plan.Snapshot.TakenAt.LocalDateTime:MM/dd/yyyy}.";
    }

    /// <summary>Raise iTunes' play counts to the phone's: a dry run in iTunes, then, if you agree, the real thing.</summary>
    [RelayCommand(CanExecute = nameof(CanPushPlays))]
    async Task PushPlays()
    {
        _pushing = true;
        try { await Run(); }
        finally { _pushing = false; }
    }

    bool CanPushPlays() => !IsRunning && CanRaisePlays;

    /// <summary>Repair the damaged MP3s: a dry run of every file, then, if you agree, the real thing.</summary>
    [RelayCommand(CanExecute = nameof(CanRepair))]
    async Task Repair()
    {
        _repairing = true;
        try { await Run(); }
        finally { _repairing = false; }
    }

    bool CanRepair() => !IsRunning;

    protected override async Task<string> Execute(CancellationToken cancel)
    {
        if (_repairing) return await RepairMp3s(cancel);
        if (_pushing) return await RaisePlays(cancel);
        SetSteps(3);
        var reporter = Reporter();
        var report = await Sta.Run(() => HealthRunner.Run(_profile.DataFolder, reporter, cancel));
        int songs = report.Issues.Select(i => i.ITunesPid ?? i.PhonePid).Distinct().Count();
        SummaryText = report.Issues.Count == 0
            ? "Nothing needs attention."
            : string.Join(", ", Order.Where(k => report.Count(k) > 0).Select(k => $"{HealthText.Title(k)}: {report.Count(k):N0}")) + ".";
        return report.Issues.Count == 0
            ? "Your library looks healthy. Nothing was changed."
            : $"{songs:N0} song{(songs == 1 ? " needs" : "s need")} attention; see below. Nothing was changed.";
    }

    async Task<string> RepairMp3s(CancellationToken cancel)
    {
        var report = HealthReport.Load(_profile.DataFolder) ?? throw new InvalidOperationException("Check your library first.");
        var damaged = report.Of(HealthIssueKind.DamagedMp3).Where(i => i.Path != null).ToList();
        if (damaged.Count == 0) throw new InvalidOperationException("The last check found no damaged MP3s.");
        SetSteps(2);

        Step("Trying each repair (dry run)");
        var ready = new List<HealthIssue>();
        foreach (var i in damaged)
        {
            cancel.ThrowIfCancellationRequested();
            var r = await Task.Run(() => Mp3Repair.Repair(i.Path!, apply: false), cancel);
            if (r.Ok)
            {
                ready.Add(i);
                Log("Dry run", $"{Name(i)}: would cut {r.JunkBytes:N0} bytes; the repaired copy checked out.", "Ready");
            }
            else Log("Dry run", $"{Name(i)}: {r.Error}", "Skipped", "warn");
            StepProgress(ready.Count, damaged.Count);
        }
        if (ready.Count == 0) throw new InvalidOperationException("None of the files can be repaired right now; see the Results below.");

        string files = ready.Count == 1 ? "1 MP3" : $"{ready.Count} MP3s";
        if (!await Dialogs.Ask($"Repair {files}?",
                $"The dry run checked a repaired copy of each. Repairing cuts the junk out of {(ready.Count == 1 ? "the file" : "each file")} " +
                "and replaces it where it is, so iTunes keeps the song's plays and playlists. Nothing is re-encoded, and each " +
                "original is kept next to it as a .bak.",
                "Repair", "Not now"))
        {
            SummaryText = "Nothing was changed.";
            return "Dry run only: nothing was changed.";
        }

        Step("Repairing");
        var repaired = new List<string>();
        int done = 0;
        foreach (var i in ready)
        {
            var r = await Task.Run(() => Mp3Repair.Repair(i.Path!, apply: true));
            if (r.Ok)
            {
                repaired.Add(r.Path);
                Log("Repair", $"{Name(i)}: cut {r.JunkBytes:N0} bytes. Original kept as {Path.GetFileName(r.BackupPath)}.");
            }
            else Log("Repair", $"{Name(i)}: {r.Error}", "Skipped", "warn");
            StepProgress(++done, ready.Count);
        }
        if (repaired.Count > 0)
        {
            report.Without(HealthIssueKind.DamagedMp3, repaired).Save(_profile.DataFolder);
            Core.Diagnostics.AppLog.Info($"Repaired {repaired.Count} MP3s; {damaged.Count - repaired.Count} skipped.");
        }
        SummaryText = "iTunes won't send a repaired file to your iPhone by itself: on the phone, remove each song's download " +
                      "(long-press it, then Remove → Remove Download), then sync. Don't play it on the phone before that: the " +
                      "old copy still fails, and each try counts as a play. If a repaired song doesn't play right on this PC, " +
                      "delete it and rename its .bak back to .mp3.";
        return repaired.Count == damaged.Count
            ? $"Repaired {(repaired.Count == 1 ? "1 MP3" : $"all {repaired.Count} MP3s")}. To get {(repaired.Count == 1 ? "it" : "them")} onto your iPhone, see below."
            : $"Repaired {repaired.Count} of {damaged.Count} MP3s; see the Results for the rest.";
    }

    async Task<string> RaisePlays(CancellationToken cancel)
    {
        SetSteps(2);
        Step("Checking in iTunes (dry run)");
        if (!ITunesComReader.IsITunesRunning()) throw new InvalidOperationException("Open iTunes first, then try again.");
        var plan = await Task.Run(() =>
        {
            using var store = _profile.Open();
            return PlayPushPlanner.Plan(store);
        }, cancel);
        if (plan.Items.Count == 0) return "Nothing to raise: iTunes already has your iPhone's plays. Nothing was changed.";

        var dry = await Sta.Run(() => ITunesPlayWriter.Push(plan.Items, apply: false, cancel: cancel));
        foreach (var r in dry) LogPlay("Dry run", r);
        foreach (var r in dry.Where(r => r.Outcome == PlayPushOutcome.UpToDate)) _raised[r.Item.ITunesPid] = r.Before;
        var ready = dry.Where(r => r.Outcome == PlayPushOutcome.WouldRaise).Select(r => r.Item).ToList();
        if (ready.Count == 0)
        {
            SummaryText = "Nothing was changed.";
            return "iTunes already has these play counts, or can't take them; see the Results. Nothing was changed.";
        }

        cancel.ThrowIfCancellationRequested();
        StepProgress(1, 1);
        Detail("Dry run done. Waiting for your OK.");
        if (!await Dialogs.Ask($"Raise the play counts of {Count(ready.Count, "song")}?",
                $"The dry run checked {(ready.Count == 1 ? "the song" : "each song")} in iTunes. Each count is raised to your " +
                "iPhone's, and its last-played date moves up if the iPhone's is later. Counts only go up; nothing else in " +
                "iTunes is changed.",
                "Raise play counts", "Not now"))
        {
            SummaryText = "Nothing was changed.";
            return "Dry run only: nothing was changed.";
        }

        Step("Raising play counts");
        var raised = await Sta.Run(() => ITunesPlayWriter.Push(ready, apply: true, progress: StepProgress));
        foreach (var r in raised) LogPlay("Play counts", r);
        foreach (var r in raised.Where(r => r.Outcome is PlayPushOutcome.Raised or PlayPushOutcome.UpToDate))
            _raised[r.Item.ITunesPid] = r.After;
        int done = raised.Count(r => r.Outcome == PlayPushOutcome.Raised), problems = raised.Count(r => !r.Ok);
        AppLog.Info($"Raised {done} iTunes play counts to the iPhone's; {problems} with problems; from snapshot #{plan.Snapshot.Id}.");
        SummaryText = "iTunes now has your iPhone's plays for these songs. Nothing needs syncing for this.";
        return $"Raised {Count(done, "play count")}." + (problems > 0 ? " Some didn't go through; see the Results." : "");
    }

    void LogPlay(string action, PlayPushResult r)
    {
        string name = SongName(r.Item.Artist, r.Item.Title);
        switch (r.Outcome)
        {
            case PlayPushOutcome.WouldRaise:
                Log(action, $"{name}: would go from {r.Before:N0} to {r.After:N0}{(r.DateChanged ? ", and last played" : "")}.", "Ready");
                break;
            case PlayPushOutcome.Raised:
                Log(action, $"{name}: {r.Before:N0} → {r.After:N0}{(r.DateChanged ? ", and last played" : "")}.");
                break;
            case PlayPushOutcome.UpToDate:
                Log(action, $"{name}: iTunes already has {r.Before:N0}.", "Up to date", "info");
                break;
            default:
                Log(action, $"{name}: {r.Detail}", "Skipped", "warn");
                break;
        }
    }

    static string Name(HealthIssue i) => SongName(i.Artist, i.Title);
    static string SongName(string artist, string title) => $"{(artist.Length > 0 ? artist : "No artist")} – {title}";
    static string Count(int n, string noun) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";
}
