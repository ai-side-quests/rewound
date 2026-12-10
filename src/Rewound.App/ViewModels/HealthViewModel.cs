using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Health;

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
/// </summary>
public sealed partial class HealthViewModel : JobViewModel
{
    // Most urgent first: files that won't play, then ones that can't sync, then tidying.
    static readonly HealthIssueKind[] Order =
    [
        HealthIssueKind.DamagedMp3, HealthIssueKind.MissingFile, HealthIssueKind.PhoneCantPlay,
        HealthIssueKind.CloudOnly, HealthIssueKind.MissingDetails,
    ];

    readonly Profile _profile;
    bool _repairing;

    public HealthViewModel(Profile profile, Dialogs dialogs) : base(dialogs)
    {
        _profile = profile;
        Finished += (_, _) => Load();
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsRunning)) RepairCommand.NotifyCanExecuteChanged(); };
    }

    public override string Title => "Library health";
    public override string RunText => "Check my library";
    public override string BusyText => _repairing ? "Repairing MP3s" : "Checking your library";

    public ObservableCollection<HealthGroup> Groups { get; } = [];
    [ObservableProperty] public partial bool HasReport { get; set; }
    [ObservableProperty] public partial bool IsHealthy { get; set; }
    [ObservableProperty] public partial string CheckedText { get; set; } = "";
    [ObservableProperty] public partial string CoverageText { get; set; } = "";

    public override void Shown() { if (!IsRunning) Load(); }

    void Load()
    {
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

    static string Name(HealthIssue i) => $"{(i.Artist.Length > 0 ? i.Artist : "No artist")} – {i.Title}";
}
