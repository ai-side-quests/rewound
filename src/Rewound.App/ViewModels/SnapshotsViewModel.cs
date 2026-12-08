using System.Collections.ObjectModel;
using Rewound.App.Services;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;

namespace Rewound.App.ViewModels;

public enum SnapshotSource { Both, PhoneOnly, ITunesOnly }

/// <summary>One snapshot in the history list.</summary>
public sealed record SnapshotItem(long Id, DateTimeOffset TakenAt, string Source, string Kind, int Songs, int Played)
{
    public string NumberText => $"#{Id}";
    public string DateText => TakenAt.LocalDateTime.ToString("MM/dd/yyyy");
    public string TimeText => TakenAt.LocalDateTime.ToString("h:mm tt");
    public string SourceText => Source switch
    {
        SnapshotSources.Both => "iPhone + iTunes",
        SnapshotSources.Phone => "iPhone",
        SnapshotSources.ITunes => "iTunes",
        SnapshotSources.Import => "Imported",
        _ => Source,
    };
    public string KindText => Kind switch
    {
        SnapshotKinds.Migration => "From MyRewound",
        SnapshotKinds.StartOfYear => "Start of year",
        SnapshotKinds.YearEnd => "End of year",
        SnapshotKinds.Auto => "Automatic",
        _ => "Manual",
    };
    /// <summary>Marks the snapshots that matter most, so they stand out in the list.</summary>
    public string KindTone => Kind is SnapshotKinds.Manual ? "neutral" : "accent";
    public string SongsText => $"{Songs:N0} songs, {Played:N0} played";
}

/// <summary>Snapshots: take one now (phone and iTunes, either alone), and the list of every snapshot so far.</summary>
public sealed partial class SnapshotsViewModel : JobViewModel
{
    readonly Profile _profile;
    readonly StatusMonitor _status;
    SnapshotSource _source = SnapshotSource.Both;
    string? _automaticKind;

    public SnapshotsViewModel(Profile profile, StatusMonitor status, Dialogs dialogs) : base(dialogs)
    {
        _profile = profile;
        _status = status;
        Sources =
        [
            new(SnapshotSource.Both, "iPhone and iTunes", Choose) { Hint = "The usual choice: each song counts the larger of the two." },
            new(SnapshotSource.PhoneOnly, "iPhone only", Choose) { Hint = "When iTunes isn't on this PC or its library is out of date." },
            new(SnapshotSource.ITunesOnly, "iTunes only", Choose) { Hint = "When the phone isn't here. Plays not synced yet are counted next time." },
        ];
        Sources.Sync(_source);
        Finished += (_, _) => { LoadHistory(); _status.Refresh(); };
    }

    void Choose(SnapshotSource source)
    {
        _source = source;
        Sources.Sync(source);
    }

    public override string Title => "Snapshots";
    public override string RunText => "Take a snapshot";
    public override string BusyText => "Taking a snapshot";

    public IReadOnlyList<Choice<SnapshotSource>> Sources { get; }
    public ObservableCollection<SnapshotItem> History { get; } = [];
    public bool HasHistory => History.Count > 0;

    public override void Shown() => LoadHistory();

    void LoadHistory()
    {
        History.Clear();
        try
        {
            using var store = _profile.Open();
            var sizes = store.SnapshotSizes();
            foreach (var s in store.Snapshots().OrderByDescending(s => s.TakenAt))
            {
                var (songs, played) = sizes.GetValueOrDefault(s.Id);
                History.Add(new SnapshotItem(s.Id, s.TakenAt, s.Source, s.Kind, songs, played));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Core.Diagnostics.AppLog.Error("Couldn't load the snapshot history.", e);
        }
        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>
    /// An automatic snapshot (the linked phone connected): the iPhone and iTunes, whatever the page has chosen, and
    /// only with the phone. Shown here like any other. True if it was saved.
    /// </summary>
    public async Task<bool> RunAutomatic(string kind)
    {
        if (IsRunning) return false;
        _automaticKind = kind;
        try { await Run(); }
        finally { _automaticKind = null; }
        return Succeeded;
    }

    protected override async Task<string> Execute(CancellationToken cancel)
    {
        bool automatic = _automaticKind != null;
        var options = new SnapshotOptions
        {
            PhoneOnly = !automatic && _source == SnapshotSource.PhoneOnly,
            ITunesOnly = !automatic && _source == SnapshotSource.ITunesOnly,
            RequirePhone = automatic,
            Kind = _automaticKind ?? SnapshotKinds.Manual,
        };
        SetSteps(options.PhoneOnly || options.ITunesOnly ? 2 : 3);
        if (automatic)
            Log("Automatic", _automaticKind == SnapshotKinds.StartOfYear
                ? "Your iPhone connected: taking this year's start-of-year snapshot."
                : "Your iPhone connected: taking today's snapshot.", "Started", "info");
        var reporter = new Reporter(this);
        var run = await Sta.Run(() =>
        {
            using var store = _profile.Open();
            return new SnapshotRunner(store).Run(options, reporter, cancel);
        });
        var saved = run.Saved!;
        SummaryText = $"Snapshot #{saved.Snapshot.Id} has {saved.Tracks:N0} songs" +
            (saved.NewTracks > 0 ? $", {saved.NewTracks:N0} of them new to Rewound." : ".");
        return run.Phone != null && run.ITunes != null
            ? $"Snapshot saved from your iPhone and iTunes: {saved.Tracks:N0} songs."
            : $"Snapshot saved from {(run.Phone != null ? "your iPhone" : "iTunes")}: {saved.Tracks:N0} songs.";
    }

    /// <summary>Turns the runner's messages into progress and Results rows.</summary>
    sealed class Reporter(SnapshotsViewModel page) : ISnapshotReporter
    {
        string _step = "";
        public void Step(string name) { _step = name; page.Step(name); }
        public void Progress(int done, int total) => page.StepProgress(done, total);
        public void Info(string message) => page.Log(_step, message);
        public void Warn(string message) => page.Log(_step, message, "Note", "warn");
    }
}
