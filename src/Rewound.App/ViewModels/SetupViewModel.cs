using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Migration;
using Rewound.Core.Storage;

namespace Rewound.App.ViewModels;

public enum SetupStep { Welcome, Checks, Profile, Phone, Import, Snapshot }

/// <summary>A step in setup's list: its number, its name, and whether it's done, on screen, or still to come.</summary>
public sealed partial class StepItem(SetupStep step, int number, string label) : ObservableObject
{
    public SetupStep Step { get; } = step;
    public int Number { get; } = number;
    public string Label { get; } = label;
    [ObservableProperty] public partial bool IsCurrent { get; set; }
    [ObservableProperty] public partial bool IsDone { get; set; }
}

/// <summary>
/// First-run setup (SPEC §3): the iTunes checks, the profile (name and data folder), linking the phone, importing
/// the MyRewound prototype's data when it's there, and the first snapshot. Every step can be skipped; Settings can
/// open setup again.
/// </summary>
public sealed partial class SetupViewModel : PageViewModel
{
    readonly SettingsStore _settings;
    readonly Profile _profile;
    readonly Dialogs _dialogs;
    readonly Action<Page> _go;
    readonly Action _takeSnapshot;
    MigrationPlan? _plan;

    public SetupViewModel(SettingsStore settings, Profile profile, StatusMonitor status, Dialogs dialogs, Action<Page> go, Action takeSnapshot)
    {
        _settings = settings;
        _profile = profile;
        Status = status;
        _dialogs = dialogs;
        _go = go;
        _takeSnapshot = takeSnapshot;
    }

    public override string Title => "Set up Rewound";
    public StatusMonitor Status { get; }
    public ObservableCollection<StepItem> Steps { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsWelcome), nameof(IsChecks), nameof(IsProfile), nameof(IsPhone), nameof(IsImport), nameof(IsSnapshot), nameof(CanGoBack), nameof(StepTitle), nameof(StepCaption))]
    public partial SetupStep Step { get; set; }

    public bool IsWelcome => Step == SetupStep.Welcome;
    public bool IsChecks => Step == SetupStep.Checks;
    public bool IsProfile => Step == SetupStep.Profile;
    public bool IsPhone => Step == SetupStep.Phone;
    public bool IsImport => Step == SetupStep.Import;
    public bool IsSnapshot => Step == SetupStep.Snapshot;
    public bool CanGoBack => Step != SetupStep.Welcome;

    public string StepTitle => Step switch
    {
        SetupStep.Welcome => "Welcome to Rewound",
        SetupStep.Checks => "iTunes",
        SetupStep.Profile => "About you",
        SetupStep.Phone => "Your iPhone",
        SetupStep.Import => "Your MyRewound data",
        _ => "Your first snapshot",
    };

    public string StepCaption => Step switch
    {
        SetupStep.Welcome => "Your year in music, from your own iPhone and iTunes. Setup takes a couple of minutes.",
        SetupStep.Checks => "Rewound reads your library from iTunes, and your phone through Apple's iPhone connection.",
        SetupStep.Profile => "Your name goes on your Rewind. Your data stays in a folder on this PC.",
        SetupStep.Phone => "Link the iPhone you listen on, so Rewound knows its play counts are yours.",
        SetupStep.Import => "You used the MyRewound prototype on this PC. Its snapshots can start your history.",
        _ => "Rewound counts the plays between snapshots, so the first one is where your history starts.",
    };

    // ---- busy and messages
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(BackCommand))]
    public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string NoteTone { get; set; } = "info";
    public bool HasNote => Note.Length > 0;
    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(HasNote));

    public override void Shown()
    {
        _plan = null;
        // First run: suggested. Run again: as it is now.
        RunInTray = _settings.Current.TrayMode || !_settings.Current.SetupDone;
        bool prototype = Directory.Exists(PrototypeImporter.DefaultFolder);
        Steps.Clear();
        int n = 0;
        foreach (var (step, label) in new[]
        {
            (SetupStep.Welcome, "Welcome"), (SetupStep.Checks, "iTunes"), (SetupStep.Profile, "About you"),
            (SetupStep.Phone, "Your iPhone"), (SetupStep.Import, "MyRewound data"), (SetupStep.Snapshot, "First snapshot"),
        })
        {
            if (step == SetupStep.Import && !prototype) continue;
            Steps.Add(new StepItem(step, ++n, label));
        }
        GoToStep(SetupStep.Welcome);
    }

    /// <summary>Shows a step (also for screenshots: --step).</summary>
    public void GoToStep(SetupStep step)
    {
        Step = step;
        Note = "";
        int at = Steps.ToList().FindIndex(s => s.Step == step);
        for (int i = 0; i < Steps.Count; i++)
        {
            Steps[i].IsCurrent = i == at;
            Steps[i].IsDone = i < at;
        }
        switch (step)
        {
            case SetupStep.Checks: _ = RunChecks(); break;
            case SetupStep.Profile: LoadProfile(); break;
            case SetupStep.Phone: LoadPhones(); break;
            case SetupStep.Import: _ = LoadImport(); break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanBack))]
    void Back()
    {
        int at = Steps.ToList().FindIndex(s => s.Step == Step);
        if (at > 0) GoToStep(Steps[at - 1].Step);
    }
    bool CanBack() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanBack))]
    async Task Next()
    {
        if (Step == SetupStep.Profile && !await SaveProfile()) return;
        int at = Steps.ToList().FindIndex(s => s.Step == Step);
        if (at < Steps.Count - 1) GoToStep(Steps[at + 1].Step);
    }

    /// <summary>Leaves setup for Home; it doesn't come back by itself (Settings can open it).</summary>
    [RelayCommand]
    void Finish()
    {
        Done();
        _go(Page.Home);
    }

    [RelayCommand]
    void TakeSnapshot()
    {
        Done();
        _takeSnapshot();
    }

    /// <summary>The last step's "Run Rewound in the tray when Windows starts" (SPEC §3). On unless tray mode was turned off.</summary>
    [ObservableProperty] public partial bool RunInTray { get; set; } = true;

    /// <summary>Turns tray mode on or off; set by the window. False: Windows said no.</summary>
    public Func<bool, bool>? SetTrayMode { get; set; }

    void Done()
    {
        _settings.Current.SetupDone = true;
        _settings.Save();
        // Only from the last step, where the box is on screen: skipping setup changes nothing.
        if (Step == SetupStep.Snapshot && RunInTray != _settings.Current.TrayMode) SetTrayMode?.Invoke(RunInTray);
    }

    // ------------------------------------------------------------------ iTunes checks

    public ObservableCollection<CheckResult> Checks { get; } = [];

    [RelayCommand]
    async Task RunChecks()
    {
        IsBusy = true;
        try
        {
            var results = await Task.Run(SetupChecks.Run);
            Checks.Clear();
            foreach (var r in results) Checks.Add(r);
            Note = results.All(r => r.State == CheckState.Good) ? "" :
                results.Any(r => r.State == CheckState.Bad) ? "Rewound can't read your music until these are fixed. You can carry on with setup and fix them after." :
                "Mostly there. You can carry on and fix this after.";
            NoteTone = results.All(r => r.State == CheckState.Good) ? "good" : results.Any(r => r.State == CheckState.Bad) ? "bad" : "warn";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] void OpenCheckAction(CheckResult? check) => Shell.Open(check?.ActionTarget ?? "");

    // ------------------------------------------------------------------ about you

    [ObservableProperty] public partial string ProfileName { get; set; } = "";
    [ObservableProperty] public partial string DataFolder { get; set; } = "";
    [ObservableProperty] public partial string FolderNote { get; set; } = "";

    void LoadProfile()
    {
        DataFolder = _profile.DataFolder;
        ProfileName = "";
        if (_profile.Exists)
        {
            try { using var store = _profile.Open(); ProfileName = ProfileSettings.Name(store) ?? ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { AppLog.Error("Setup couldn't read the profile.", e); }
        }
        UpdateFolderNote();
    }

    partial void OnDataFolderChanged(string value) => UpdateFolderNote();

    void UpdateFolderNote() =>
        FolderNote = File.Exists(Path.Combine(DataFolder, RewoundStore.FileName))
            ? "Rewound data is already in this folder, so Rewound carries on with it."
            : SamePath(DataFolder, AppSettings.DefaultDataFolder)
                ? "Documents\\Rewound, made when you continue. Snapshots, your Rewinds and logs go here."
                : "Rewound makes its files here when you continue.";

    [RelayCommand]
    void ChangeFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose a folder for Rewound's data",
            InitialDirectory = Directory.Exists(DataFolder) ? DataFolder : Path.GetDirectoryName(AppSettings.DefaultDataFolder),
        };
        if (dialog.ShowDialog(Application.Current.MainWindow) == true) DataFolder = dialog.FolderName;
    }

    [RelayCommand] void UseDefaultFolder() => DataFolder = AppSettings.DefaultDataFolder;

    async Task<bool> SaveProfile()
    {
        string folder = DataFolder.Trim();
        if (!Path.IsPathFullyQualified(folder))
        {
            Say("Choose a folder with a full path, like D:\\Rewound.", "bad");
            return false;
        }
        IsBusy = true;
        try
        {
            bool moved = !SamePath(folder, _profile.DataFolder);
            _settings.Current.DataFolder = SamePath(folder, AppSettings.DefaultDataFolder) ? null : folder;
            _settings.Save();
            string name = ProfileName.Trim();
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                using var store = _profile.Open();
                if (name.Length > 0) ProfileSettings.SetName(store, name);
            });
            if (moved) AppLog.Initialize(folder);
            AppLog.Info($"Setup: data folder {folder}.");
            Status.Refresh();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Setup couldn't make the profile.", e);
            Say($"Couldn't use {folder}: {e.Message}", "bad");
            return false;
        }
        finally { IsBusy = false; }
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ the phone

    [ObservableProperty] public partial string LinkedPhones { get; set; } = "";
    public bool HasLinkedPhones => LinkedPhones.Length > 0;
    partial void OnLinkedPhonesChanged(string value) => OnPropertyChanged(nameof(HasLinkedPhones));

    void LoadPhones()
    {
        try
        {
            using var store = _profile.Open();
            var names = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).Select(d => d.Name).ToList();
            LinkedPhones = names.Count == 0 ? "" : $"Linked: {string.Join(", ", names)}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Setup couldn't read the linked phones.", e);
            LinkedPhones = "";
        }
    }

    [RelayCommand]
    async Task LinkPhone()
    {
        IsBusy = true;
        try
        {
            var answer = await PhoneLinkFlow.Run(_profile, _dialogs);
            Say(answer.Text, answer.Tone);
            if (answer.Linked) { LoadPhones(); Status.Refresh(); }
        }
        finally { IsBusy = false; }
    }

    // ------------------------------------------------------------------ MyRewound

    [ObservableProperty] public partial string ImportSummary { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ImportCommand))] public partial bool CanImport { get; set; }
    public ObservableCollection<string> ImportLog { get; } = [];
    public string ImportFrom => PrototypeImporter.DefaultFolder;

    async Task LoadImport()
    {
        ImportLog.Clear();
        CanImport = false;
        try
        {
            _plan = await Task.Run(() => { using var store = _profile.Open(); return new PrototypeImporter(store).Plan(PrototypeImporter.DefaultFolder); });
            var items = _plan.Items;
            int fresh = items.Count(i => !i.AlreadyImported);
            ImportSummary = items.Count == 0
                ? "There are no snapshots in it, so there's nothing to import."
                : (items.Count == 1 ? $"It holds 1 snapshot, from {items[0].TakenAt.LocalDateTime:MM/dd/yyyy}."
                    : $"It holds {Count(items.Count, "snapshot")}, from {items[0].TakenAt.LocalDateTime:MM/dd/yyyy} to {items[^1].TakenAt.LocalDateTime:MM/dd/yyyy}.") +
                  (fresh == 0 ? " They're all imported already." : fresh < items.Count ? $" {Count(fresh, "is", "are")} new." : "");
            CanImport = fresh > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Setup couldn't look at the MyRewound folder.", e);
            ImportSummary = $"Couldn't read it: {e.Message}";
        }
    }

    static string Count(int n, string one, string? many = null) =>
        many is null ? $"{n:N0} {one}{(n == 1 ? "" : "s")}" : $"{n:N0} {(n == 1 ? one : many)}";

    [RelayCommand(CanExecute = nameof(CanImport))]
    async Task Import()
    {
        if (_plan is null) return;
        IsBusy = true;
        CanImport = false;
        var plan = _plan;
        var ui = Application.Current.Dispatcher;
        try
        {
            var results = await Task.Run(() =>
            {
                using var store = _profile.Open();
                return new PrototypeImporter(store).Import(plan, line => ui.BeginInvoke(() => ImportLog.Add(line)));
            });
            Say($"Imported {Count(results.Count, "snapshot")}. MyRewound's folder wasn't changed.", "good");
            Status.Refresh();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException
                                      or Rewound.Core.Library.PhoneSchemaException)
        {
            AppLog.Error("Importing MyRewound data failed.", e);
            Say($"The import stopped: {e.Message}", "bad");
        }
        finally { IsBusy = false; }
    }

    void Say(string text, string tone)
    {
        NoteTone = tone;
        Note = text;
    }
}
