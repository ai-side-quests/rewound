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
            "The junk can be cut out without re-encoding; Rewound will offer that repair, with a backup, in a coming update.",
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

    public HealthViewModel(Profile profile, Dialogs dialogs) : base(dialogs)
    {
        _profile = profile;
        Finished += (_, _) => Load();
    }

    public override string Title => "Library health";
    public override string RunText => "Check my library";
    public override string BusyText => "Checking your library";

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
            if (report.Count(kind) > 0) Groups.Add(new HealthGroup(kind, report.Of(kind)));
        IsHealthy = Groups.Count == 0;
        CheckedText = $"Last checked {report.ScannedAt.LocalDateTime:MM/dd/yyyy} at {report.ScannedAt.LocalDateTime:h:mm tt}";
        var parts = new List<string>();
        if (report.ITunesSongs > 0) parts.Add($"{report.ITunesSongs:N0} songs in iTunes ({report.Mp3sChecked:N0} MP3 files opened)");
        if (report.PhonePulledAt is { } at) parts.Add($"{report.PhoneSongs:N0} on your iPhone as of {at.LocalDateTime:MM/dd/yyyy}");
        CoverageText = parts.Count > 0 ? $"Checked {string.Join(" and ", parts)}." : "";
    }

    protected override async Task<string> Execute(CancellationToken cancel)
    {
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
}
