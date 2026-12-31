using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Counting;
using Rewound.Core.Diagnostics;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;

namespace Rewound.App.ViewModels;

/// <summary>A phone linked to the profile.</summary>
public sealed record PhoneItem(string Name, string Detail, bool IsRetired);

/// <summary>
/// Settings (SPEC §11, docs/UI.md). Every change is saved as it's made: app settings to settings.json, profile
/// settings to the profile's database. Typed text saves after a short pause.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    readonly SettingsStore _settings;
    readonly ThemeManager _themes;
    readonly Profile _profile;
    readonly StatusMonitor _status;
    readonly Dialogs _dialogs;
    readonly DispatcherTimer _nameTyping = new() { Interval = TimeSpan.FromMilliseconds(600) };
    bool _loading;

    public SettingsViewModel(SettingsStore settings, ThemeManager themes, Profile profile, StatusMonitor status, Dialogs dialogs, Updater updates)
    {
        Updates = updates;
        _settings = settings;
        _themes = themes;
        _profile = profile;
        _status = status;
        _dialogs = dialogs;

        BasicThemes = ThemeManager.Themes.Where(t => !t.IsColorTheme).Select(t => ThemeChoice(t)).ToList();
        ColorThemeChoices = ThemeManager.Themes.Where(t => t.IsColorTheme).Select(t => ThemeChoice(t)).ToList();
        StartPages =
        [
            new(Page.Home, "Home", SetStartPage),
            new(Page.Rewind, "Rewind", SetStartPage),
            new(Page.Snapshots, "Snapshots", SetStartPage),
            new(Page.Settings, "Settings", SetStartPage),
        ];
        CountSources =
        [
            new(CountSource.Max, "iPhone and iTunes", SetCountSource) { Hint = "Each song counts the larger of its two play counts. Recommended." },
            new(CountSource.PhoneOnly, "iPhone only", SetCountSource) { Hint = "For when you also play music in iTunes on this PC and don't want those plays." },
            new(CountSource.ITunesOnly, "iTunes only", SetCountSource) { Hint = "For when the phone isn't part of your listening." },
        ];
        Exclusions = new ExclusionsEditor(profile);
        Streaming = new StreamingEditor(profile, dialogs);
        _nameTyping.Tick += (_, _) => { _nameTyping.Stop(); SaveName(); };
        _themes.Changed += (_, _) => SyncThemes();
    }

    public override string Title => "Settings";

    public IReadOnlyList<Choice<AppTheme>> BasicThemes { get; }
    public IReadOnlyList<Choice<AppTheme>> ColorThemeChoices { get; }
    /// <summary>The theme menu above the theme button: Follow Windows, Light and Dark, then the color themes.</summary>
    public IEnumerable<Choice<AppTheme>> AllThemes => BasicThemes.Concat(ColorThemeChoices);
    public IReadOnlyList<Choice<Page>> StartPages { get; }
    public IReadOnlyList<Choice<CountSource>> CountSources { get; }
    public ObservableCollection<PhoneItem> Phones { get; } = [];
    public ExclusionsEditor Exclusions { get; }
    /// <summary>The Music you stream card: the user's Spotify history.</summary>
    public StreamingEditor Streaming { get; }
    /// <summary>The Updates card: what's available, the download, Check now and the automatic-check switch.</summary>
    public Updater Updates { get; }

    [ObservableProperty] public partial bool ColorThemes { get; set; }
    [ObservableProperty] public partial bool ThemeAnimations { get; set; }
    [ObservableProperty] public partial string ProfileName { get; set; } = "";
    [ObservableProperty] public partial string SaveStatus { get; set; } = "";
    [ObservableProperty] public partial string BannerText { get; set; } = "";
    [ObservableProperty] public partial string BannerTone { get; set; } = "good";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(LinkPhoneCommand))] public partial bool IsLinking { get; set; }
    [ObservableProperty] public partial bool TrayMode { get; set; }
    [ObservableProperty] public partial bool AutoSnapshots { get; set; } = true;
    [ObservableProperty] public partial bool StartOfYearReminder { get; set; } = true;
    [ObservableProperty] public partial bool RewindReminder { get; set; } = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RewindMonthText))] public partial int RewindMonth { get; set; } = 12;
    [ObservableProperty] public partial string TrayNote { get; set; } = "";

    public string RewindMonthText => CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(RewindMonth);
    public bool HasTrayNote => TrayNote.Length > 0;
    partial void OnTrayNoteChanged(string value) => OnPropertyChanged(nameof(HasTrayNote));

    /// <summary>Turns tray mode on or off (the setting, the Run key and the icon); set by the window. False: Windows said no.</summary>
    public Func<bool, bool>? SetTrayMode { get; set; }

    public bool HasBanner => BannerText.Length > 0;
    public bool HasPhones => Phones.Count > 0;
    public string DataFolder => _profile.DataFolder;
    public string SettingsFile => _settings.FilePath;
    partial void OnBannerTextChanged(string value) => OnPropertyChanged(nameof(HasBanner));

    public override void Shown()
    {
        _loading = true;
        ColorThemes = _settings.Current.ColorThemes;
        ThemeAnimations = _settings.Current.ThemeAnimations;
        StartPages.Sync(_settings.Current.StartPage);
        SyncThemes();
        TrayMode = _settings.Current.TrayMode;
        UpdateTrayNote();
        _ = Exclusions.Load();
        _ = Streaming.Load();
        try
        {
            using var store = _profile.Open();
            ProfileName = ProfileSettings.Name(store) ?? "";
            CountSources.Sync(ProfileSettings.CountSource(store));
            var schedule = ProfileSettings.Schedule(store);
            AutoSnapshots = schedule.AutoSnapshots;
            StartOfYearReminder = schedule.StartOfYearReminder;
            RewindReminder = schedule.RewindReminderMonth > 0;
            RewindMonth = schedule.RewindReminderMonth > 0 ? schedule.RewindReminderMonth : 12;
            LoadPhones(store);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Settings couldn't read the profile.", e);
            Banner($"Couldn't read the profile in {DataFolder}: {e.Message}", "bad");
        }
        _loading = false;
    }

    Choice<AppTheme> ThemeChoice(ThemeInfo t) => new(t.Theme, t.Label, theme => ChooseTheme(theme))
    {
        Swatches = t.Swatches,
        IsAnimated = t.IsAnimated,
        Glyph = t.Theme switch { AppTheme.System => Helpers.Glyphs.Monitor, AppTheme.Light => Helpers.Glyphs.Sun, AppTheme.Dark => Helpers.Glyphs.Moon, _ => null },
    };

    /// <summary>Applies and saves a theme (from Settings, the theme menu or the theme button).</summary>
    public void ChooseTheme(AppTheme theme)
    {
        if (_loading) return;
        _themes.Apply(theme);
        Change(s => s.Theme = theme);
    }

    void SyncThemes()
    {
        BasicThemes.Sync(_themes.Selected);
        ColorThemeChoices.Sync(_themes.Selected);
    }

    partial void OnColorThemesChanged(bool value)
    {
        if (_loading) return;
        Change(s => s.ColorThemes = value);
        // Turning them off puts a color theme in use back to following Windows.
        if (!value && ThemeManager.Info(_themes.Selected).IsColorTheme) ChooseTheme(AppTheme.System);
    }

    partial void OnThemeAnimationsChanged(bool value)
    {
        if (!_loading) Change(s => s.ThemeAnimations = value);
    }

    partial void OnProfileNameChanged(string value)
    {
        if (_loading) return;
        SaveStatus = "";
        _nameTyping.Stop();
        _nameTyping.Start();
    }

    void SaveName() => WithStore(store => ProfileSettings.SetName(store, ProfileName));

    // A list of radio buttons doesn't uncheck the others by itself: each choice syncs its list.
    void SetCountSource(CountSource source)
    {
        CountSources.Sync(source);
        if (!_loading) WithStore(store => ProfileSettings.SetCountSource(store, source));
    }

    void SetStartPage(Page page)
    {
        StartPages.Sync(page);
        Change(s => s.StartPage = page);
    }

    /// <summary>Raised after any change, so the window can follow (start page, animations).</summary>
    public event EventHandler? SettingsChanged;

    void Change(Action<AppSettings> edit)
    {
        if (_loading) return;
        edit(_settings.Current);
        _settings.Save();
        SaveStatus = "Saved";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    void WithStore(Action<RewoundStore> edit)
    {
        try
        {
            using var store = _profile.Open();
            edit(store);
            SaveStatus = "Saved";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Couldn't save a profile setting.", e);
            Banner($"Couldn't save: {e.Message}", "bad");
        }
    }

    // ---- tray mode, automatic snapshots and reminders

    partial void OnTrayModeChanged(bool value)
    {
        if (_loading) return;
        if (SetTrayMode?.Invoke(value) == false)
        {
            _loading = true;
            TrayMode = !value;
            _loading = false;
            Banner("Windows didn't let Rewound change its startup apps, so nothing changed. The log has the details.", "bad");
            return;
        }
        SaveStatus = "Saved";
        UpdateTrayNote();
    }

    void UpdateTrayNote()
    {
        var notes = new List<string>();
        if (TrayMode && StartWithWindows.IsDisabledByWindows)
            notes.Add("Rewound is turned off in Windows' startup apps, so it won't start with Windows. Turn it on in Settings > Apps > Startup.");
        if (AppleConnection.HelperEnabled() == false)
            notes.Add($"\"{AppleConnection.HelperName}\" is turned off in Windows' startup apps. It's what lets Rewound reach your iPhone, so until iTunes " +
                      "has been opened after a restart, automatic snapshots can't happen. Turn it on in Settings > Apps > Startup.");
        TrayNote = string.Join("\n\n", notes);
    }

    partial void OnAutoSnapshotsChanged(bool value)
    {
        if (!_loading) WithStore(store => ProfileSettings.SetAutoSnapshots(store, value));
    }

    partial void OnStartOfYearReminderChanged(bool value)
    {
        if (!_loading) WithStore(store => ProfileSettings.SetStartOfYearReminder(store, value));
    }

    partial void OnRewindReminderChanged(bool value) => SaveRewindMonth();

    [RelayCommand] void PreviousMonth() { RewindMonth = RewindMonth == 1 ? 12 : RewindMonth - 1; SaveRewindMonth(); }
    [RelayCommand] void NextMonth() { RewindMonth = RewindMonth == 12 ? 1 : RewindMonth + 1; SaveRewindMonth(); }

    void SaveRewindMonth()
    {
        if (!_loading) WithStore(store => ProfileSettings.SetRewindReminderMonth(store, RewindReminder ? RewindMonth : 0));
    }

    [RelayCommand] void OpenStartupApps() => Shell.Open(AppleConnection.StartupApps);

    // ---- phones

    void LoadPhones(RewoundStore store)
    {
        Phones.Clear();
        foreach (var d in store.Devices().OrderBy(d => d.RetiredAt.HasValue).ThenByDescending(d => d.LinkedAt))
        {
            string detail = d.RetiredAt is { } r ? $"Replaced {r.LocalDateTime:MM/dd/yyyy}"
                : d.Udid is null ? "Imported from MyRewound; plug the phone in and link it"
                : $"Linked {d.LinkedAt.LocalDateTime:MM/dd/yyyy}";
            Phones.Add(new PhoneItem(d.Name, detail, d.RetiredAt.HasValue));
        }
        OnPropertyChanged(nameof(HasPhones));
    }

    [RelayCommand(CanExecute = nameof(CanLink))]
    async Task LinkPhone()
    {
        IsLinking = true;
        BannerText = "";
        try
        {
            var answer = await PhoneLinkFlow.Run(_profile, _dialogs);
            Banner(answer.Text, answer.Tone);
            if (answer.Linked)
            {
                using (var store = _profile.Open()) LoadPhones(store);
                _status.Refresh();
            }
        }
        finally { IsLinking = false; }
    }

    bool CanLink() => !IsLinking;

    // ---- folders and reset

    [RelayCommand] void OpenDataFolder() => Shell.Open(DataFolder);
    [RelayCommand] void OpenSettingsFolder() => Shell.Reveal(SettingsFile);
    [RelayCommand] void DismissBanner() => BannerText = "";

    /// <summary>Opens setup again (the checks, profile, phone and first snapshot); set by the window.</summary>
    public Action? RunSetup { get; set; }
    [RelayCommand] void OpenSetup() => RunSetup?.Invoke();

    [RelayCommand]
    async Task ResetAppearance()
    {
        if (!await _dialogs.Ask("Reset appearance?", "The theme, color themes, animations and start page go back to how Rewound comes. Your profile and data aren't touched.", "Reset"))
            return;
        var s = _settings.Current;
        s.Theme = AppTheme.System; s.ColorThemes = false; s.ThemeAnimations = true; s.StartPage = Page.Home;
        _settings.Save();
        _themes.Apply(AppTheme.System);
        Shown();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        Banner("Appearance is back to how Rewound comes.", "good");
    }

    void Banner(string text, string tone)
    {
        BannerTone = tone;
        BannerText = text;
    }
}
