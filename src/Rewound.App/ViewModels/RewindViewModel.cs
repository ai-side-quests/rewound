using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>
/// Rewind (SPEC §7): the year's report as story pages. The pages are HTML in WebView2 (Web\rewind.*); this builds
/// the report and hands the page what to show as a JSON message. Saving a copy and finalizing a year are here too.
/// </summary>
public sealed partial class RewindViewModel : PageViewModel
{
    static readonly JsonSerializerOptions Compact = new(WrappedBuilder.Json) { WriteIndented = false };

    readonly Profile _profile;
    readonly ThemeManager _themes;
    List<int> _years = [];
    WrappedReport? _report;
    string? _builtFor;
    int _loads;

    public RewindViewModel(Profile profile, ThemeManager themes, Dialogs dialogs)
    {
        _profile = profile;
        _themes = themes;
        Dialogs = dialogs;
        PageMessage = Message("Rewinding your year…", null);
        Share = new SharePanel((text, tone, file) => { SavedFile = file ?? ""; Banner(text, tone); });
        themes.Changed += (_, _) => ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public override string Title => "Rewind";

    public Dialogs Dialogs { get; }

    /// <summary>Share images, shown over the story pages.</summary>
    public SharePanel Share { get; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PreviousYearCommand), nameof(NextYearCommand))]
    public partial int Year { get; set; } = DateTime.Now.Year;

    [ObservableProperty] public partial string Caption { get; set; } = "Your year in music, one page at a time.";
    [ObservableProperty] public partial string FinalizedText { get; set; } = "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(SaveCommand), nameof(FinalizeCommand), nameof(PreviousYearCommand), nameof(NextYearCommand), nameof(OpenShareCommand))]
    public partial bool IsBuilding { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(FinalizeCommand), nameof(OpenShareCommand))]
    public partial bool HasReport { get; set; }

    [ObservableProperty] public partial string BannerText { get; set; } = "";
    [ObservableProperty] public partial string BannerTone { get; set; } = "good";
    [ObservableProperty] public partial string SavedFile { get; set; } = "";
    public bool HasBanner => BannerText.Length > 0;
    public bool HasSavedFile => SavedFile.Length > 0;
    public bool IsFinalized => FinalizedText.Length > 0;
    public bool HasYears => _years.Count > 1;
    partial void OnBannerTextChanged(string value) => OnPropertyChanged(nameof(HasBanner));
    partial void OnSavedFileChanged(string value) => OnPropertyChanged(nameof(HasSavedFile));
    partial void OnFinalizedTextChanged(string value) => OnPropertyChanged(nameof(IsFinalized));

    /// <summary>What the page shows now, as the JSON message for it: the report, or a note instead of one.</summary>
    public string PageMessage { get; private set; }
    public event EventHandler? PageMessageChanged;
    public event EventHandler? ThemeChanged;

    /// <summary>The story page last shown, so coming back to Rewind (or refreshing) stays on it.</summary>
    public string? PageId { get; set; }

    /// <summary>The story pages of the report on screen, in order (the page reports them; for screenshots).</summary>
    public IReadOnlyList<string> PageIds { get; set; } = [];

    /// <summary>Goes to another page of the window (Ctrl+1 to Ctrl+7 pressed inside the story pages).</summary>
    public Action<Page>? GoTo { get; set; }

    /// <summary>The Rewind on screen, if one is built.</summary>
    public WrappedReport? Report => _report;

    public string ThemeMessage(bool motion) => JsonSerializer.Serialize(_themes.WebTheme(motion));

    public override void Shown() => _ = Load(false);

    // ------------------------------------------------------------------ building

    async Task Load(bool force)
    {
        int load = ++_loads;
        int year = Year;
        string? builtFor = _builtFor;
        IsBuilding = true;
        try
        {
            var (years, report, key, finalized) = await Task.Run<(List<int>, WrappedReport?, string, DateTimeOffset?)>(() =>
            {
                using var store = _profile.Open();
                var snapshots = store.Snapshots();
                if (snapshots.Count == 0) return ([], null, "none", null);
                var ys = snapshots.Select(s => s.TakenAt.LocalDateTime.Year).Distinct().Order().ToList();
                if (!ys.Contains(year)) year = ys[^1];
                var source = ProfileSettings.CountSource(store);
                // Exclusions change the stats too, so they're part of what the Rewind was built for.
                string k = $"{year}|{snapshots[^1].Id}|{source}|{string.Join(";", store.Exclusions().Select(e => $"{e.Kind}:{e.Value}"))}";
                if (!force && k == builtFor) return (ys, _report, k, null);
                var r = new WrappedBuilder(store).Build(new WrappedOptions { Year = year, CountSource = source });
                return (ys, r, k, store.FinalizedReport(year)?.GeneratedAt);
            });
            if (load != _loads) return;   // a newer load started meanwhile

            _years = years;
            OnPropertyChanged(nameof(HasYears));
            if (report is null)
            {
                _report = null;
                _builtFor = null;
                HasReport = false;
                if (Share.IsOpen) Share.CloseCommand.Execute(null);
                Caption = "Your year in music, one page at a time.";
                FinalizedText = "";
                Show(Message("Nothing to rewind yet",
                    "Rewound counts your plays between snapshots. Take your first snapshot on Home or Snapshots, and your Rewind starts from there."));
                return;
            }
            if (ReferenceEquals(report, _report)) return;   // nothing changed since it was built

            _report = report;
            _builtFor = key;
            Year = report.Year;
            HasReport = true;
            bool sofar = report.Period.To < new DateTimeOffset(report.Year, 12, 31, 0, 0, 0, report.Period.To.Offset);
            Caption = $"Your {report.Year}{(sofar ? " so far" : "")}, from your snapshots up to {report.Period.EndSnapshotAt.LocalDateTime:MM/dd/yyyy}.";
            FinalizedText = finalized is { } f ? $"Finalized {f.LocalDateTime:MM/dd/yyyy}" : "";
            Show(JsonSerializer.Serialize(new { type = "report", page = PageId, report }, Compact));
            if (Share.IsOpen) OpenShare();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("The Rewind couldn't be built.", e);
            if (load != _loads) return;
            HasReport = false;
            _builtFor = null;
            Show(Message("Your Rewind couldn't be built", e.Message));
        }
        finally
        {
            if (load == _loads) IsBuilding = false;
        }
    }

    void Show(string message)
    {
        PageMessage = message;
        PageMessageChanged?.Invoke(this, EventArgs.Empty);
    }

    static string Message(string title, string? text) =>
        JsonSerializer.Serialize(new { type = "message", kicker = "Rewind", title, text }, Compact);

    // ------------------------------------------------------------------ messages from the page

    public void Received(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            switch (m.GetProperty("type").GetString())
            {
                case "page":
                    PageId = m.GetProperty("id").GetString();
                    break;
                case "shortcut":
                    if (int.TryParse(m.GetProperty("key").GetString(), out int n) && n is >= 1 and <= 9) GoTo?.Invoke((Page)(n - 1));
                    break;
                case "pages":
                    PageIds = [.. m.GetProperty("ids").EnumerateArray().Select(x => x.GetString() ?? "")];
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            AppLog.Info($"The Rewind page sent a message Rewound doesn't know: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ commands

    [RelayCommand(CanExecute = nameof(CanPrevious))]
    void PreviousYear() { Year = _years.Where(y => y < Year).Max(); BannerText = ""; _ = Load(false); }
    bool CanPrevious() => !IsBuilding && _years.Any(y => y < Year);

    [RelayCommand(CanExecute = nameof(CanNext))]
    void NextYear() { Year = _years.Where(y => y > Year).Min(); BannerText = ""; _ = Load(false); }
    bool CanNext() => !IsBuilding && _years.Any(y => y > Year);

    [RelayCommand(CanExecute = nameof(NotBuilding))]
    Task Refresh() { BannerText = ""; return Load(true); }
    bool NotBuilding() => !IsBuilding;

    /// <summary>Saves the report as JSON in the profile's exports folder (and in the profile, like "wrapped --save").</summary>
    [RelayCommand(CanExecute = nameof(CanUse))]
    async Task Save()
    {
        if (_report is not { } report) return;
        try
        {
            string file = await Task.Run(() =>
            {
                string json = JsonSerializer.Serialize(report, WrappedBuilder.Json);
                string path = Path.Combine(_profile.DataFolder, "exports", $"Rewind {report.Year}.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, json, new UTF8Encoding(false));
                using var store = _profile.Open();
                store.SaveReport(new ReportRow(report.Year, report.GeneratedAt, false, json));
                return path;
            });
            SavedFile = file;
            Banner($"Saved a copy of your {report.Year} Rewind to {file}.", "good");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Saving the Rewind failed.", e);
            SavedFile = "";
            Banner($"Couldn't save the Rewind: {e.Message}", "bad");
        }
    }

    /// <summary>Keeps this Rewind as the one next year's compares with (arrows on the top lists, minutes change).</summary>
    [RelayCommand(CanExecute = nameof(CanUse))]
    async Task Finalize()
    {
        if (_report is not { } report) return;
        bool over = report.Period.To.LocalDateTime >= new DateTime(report.Year, 12, 31);
        string message =
            $"Rewound keeps this Rewind as the one your {report.Year + 1} Rewind compares with: the arrows on your top songs and artists, and the change in minutes." +
            (over ? "" : $"\n\n{report.Year} isn't over yet, so plays after {report.Period.To.LocalDateTime:MM/dd/yyyy} won't be in it. You can finalize again later, and the latest one counts.") +
            (IsFinalized ? $"\n\nThis replaces the one you finalized before ({FinalizedText.Replace("Finalized ", "")})." : "");
        if (!await Dialogs.Ask($"Finalize your {report.Year} Rewind?", message, "Finalize")) return;
        try
        {
            await Task.Run(() =>
            {
                using var store = _profile.Open();
                store.SaveReport(new ReportRow(report.Year, report.GeneratedAt, true, JsonSerializer.Serialize(report, WrappedBuilder.Json)));
                store.FinalizeReport(report.Year, report.GeneratedAt);
            });
            FinalizedText = $"Finalized {DateTime.Now:MM/dd/yyyy}";
            Banner($"Your {report.Year} Rewind is finalized. Next year's Rewind compares with it.", "good");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Finalizing the Rewind failed.", e);
            Banner($"Couldn't finalize: {e.Message}", "bad");
        }
    }

    bool CanUse() => HasReport && !IsBuilding;

    [RelayCommand(CanExecute = nameof(CanUse))]
    void OpenShare()
    {
        if (_report is { } report)
            Share.Open("Share your Rewind", [.. ShareRenderer.Cards.Select(c => new ShareCardSpec(c.Id, c.Id, c.Title, report))],
                report, $"Rewind {report.Year}");
    }

    [RelayCommand] void ShowSaved() => Shell.Reveal(SavedFile);
    [RelayCommand] void DismissBanner() => BannerText = "";

    void Banner(string text, string tone)
    {
        BannerTone = tone;
        BannerText = text;
    }
}
