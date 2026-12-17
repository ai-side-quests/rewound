using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Helpers;
using Rewound.App.Services;

namespace Rewound.App.ViewModels;

/// <summary>An entry in the rail.</summary>
public sealed partial class NavItem(Page page, string label, string glyph, string shortcut, Action<Page> go) : ObservableObject
{
    public Page Page { get; } = page;
    public string Label { get; } = label;
    public string Glyph { get; } = glyph;
    public string ToolTip { get; } = $"{label} ({shortcut})";

    [ObservableProperty] public partial bool IsSelected { get; set; }
    /// <summary>The accent dot (Changelog: changes not seen yet; Settings: an update is available).</summary>
    [ObservableProperty] public partial bool HasDot { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value) go(Page);
    }
}

/// <summary>The window: the rail, the page on show, the theme button, the status bar and the dialog overlay.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    readonly SettingsStore _settings;
    readonly ThemeManager _themes;
    readonly Dictionary<Page, PageViewModel> _pages;
    readonly bool _manageStartup;

    /// <param name="manageStartup">
    /// Whether tray mode may change Windows' Run key: not for a test run with its own settings file, which would
    /// otherwise take the real one's place.
    /// </param>
    public MainViewModel(SettingsStore settings, ThemeManager themes, Profile profile, bool manageStartup = true)
    {
        _settings = settings;
        _themes = themes;
        _manageStartup = manageStartup;
        Profile = profile;
        Dialogs = new Dialogs();
        Status = new StatusMonitor(profile);

        Snapshots = new SnapshotsViewModel(profile, Status, Dialogs);
        Health = new HealthViewModel(profile, Dialogs);
        Playlists = new PlaylistsViewModel(profile, Dialogs);
        Automation = new Automation(profile, Status, Snapshots) { Paused = () => IsSetup };
        Updates = new Updater(settings, Dialogs) { BusyWith = () => IsBusy ? BusyText : null };
        Settings = new SettingsViewModel(settings, themes, profile, Status, Dialogs, Updates) { SetTrayMode = SetTrayMode };
        _pages = new()
        {
            [Page.Home] = new HomeViewModel(profile, Status, TakeSnapshot, () => Go(Page.Rewind)),
            [Page.Rewind] = new RewindViewModel(profile, themes, Dialogs) { GoTo = page => Go(page) },
            [Page.Snapshots] = Snapshots,
            [Page.Health] = Health,
            [Page.Playlists] = Playlists,
            [Page.Friends] = new FriendsViewModel(profile, Dialogs),
            [Page.Settings] = Settings,
            [Page.Changelog] = new ChangelogViewModel(),
            [Page.About] = new AboutViewModel(profile, settings),
            [Page.Setup] = new SetupViewModel(settings, profile, Status, Dialogs, Go, TakeSnapshot) { SetTrayMode = SetTrayMode },
        };
        Settings.RunSetup = () => Go(Page.Setup);

        MainPages =
        [
            new(Page.Home, "Home", Glyphs.Home, "Ctrl+1", Go),
            new(Page.Rewind, "Rewind", Glyphs.Rewind, "Ctrl+2", Go),
            new(Page.Snapshots, "Snapshots", Glyphs.Camera, "Ctrl+3", Go),
            new(Page.Health, "Library health", Glyphs.Health, "Ctrl+4", Go),
            new(Page.Playlists, "Playlists", Glyphs.Playlists, "Ctrl+5", Go),
            new(Page.Friends, "Friends", Glyphs.Friends, "Ctrl+6", Go),
        ];
        OtherPages =
        [
            new(Page.Settings, "Settings", Glyphs.Settings, "Ctrl+7", Go),
            new(Page.Changelog, "Changelog", Glyphs.List, "Ctrl+8", Go) { HasDot = settings.Current.ChangelogSeen != AppInfo.Version },
            new(Page.About, "About", Glyphs.Info, "Ctrl+9", Go),
        ];

        foreach (var job in Jobs)
            job.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(JobViewModel.IsRunning)) { OnPropertyChanged(nameof(BusyText)); OnPropertyChanged(nameof(IsBusy)); }
            };
        themes.Changed += (_, _) => { OnPropertyChanged(nameof(ThemeGlyph)); OnPropertyChanged(nameof(ThemeToolTip)); OnPropertyChanged(nameof(LightsOn)); };
        Settings.SettingsChanged += (_, _) => OnPropertyChanged(nameof(LightsOn));
        // A dot on Settings while an update is waiting there.
        Updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Updater.IsAvailable)) OtherPages[0].HasDot = Updates.IsAvailable;
        };
    }

    public Profile Profile { get; }
    public Dialogs Dialogs { get; }
    public StatusMonitor Status { get; }
    public SnapshotsViewModel Snapshots { get; }
    public HealthViewModel Health { get; }
    public PlaylistsViewModel Playlists { get; }
    IEnumerable<JobViewModel> Jobs => [Snapshots, Health, Playlists];
    public Automation Automation { get; }
    public Updater Updates { get; }
    public SettingsViewModel Settings { get; }
    public IReadOnlyList<NavItem> MainPages { get; }
    public IReadOnlyList<NavItem> OtherPages { get; }

    public string AppName => AppInfo.Name;
    public string Tagline => AppInfo.Tagline;
    public string VersionLabel => AppInfo.VersionLabel;
    public string Credit => $"By {AppInfo.Author}";
    public string TodayText => DateTime.Now.ToString("MM/dd/yyyy");

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSetup))] public partial PageViewModel? CurrentPage { get; set; }

    /// <summary>Setup has the window to itself: the rail steps aside.</summary>
    public bool IsSetup => CurrentPage is SetupViewModel;

    /// <summary>Tray mode was turned on or off (the app adds or removes the tray icon).</summary>
    public event EventHandler<bool>? TrayModeChanged;

    /// <summary>
    /// Turns tray mode on or off: the setting, starting with Windows (the Run key), and the icon. False if Windows
    /// wouldn't change the Run key; the setting is then left as it was.
    /// </summary>
    public bool SetTrayMode(bool on)
    {
        if (_manageStartup && !StartWithWindows.Set(on)) return false;
        if (_settings.Current.TrayMode != on)
        {
            _settings.Current.TrayMode = on;
            _settings.Save();
        }
        TrayModeChanged?.Invoke(this, on);
        return true;
    }

    /// <summary>Re-reads the page on show: after the window comes back from the tray, things may have changed.</summary>
    public void RefreshPage() => CurrentPage?.Shown();

    /// <summary>Home's, setup's and the tray's "Take a snapshot": the Snapshots page, running.</summary>
    public void TakeSnapshot()
    {
        Go(Page.Snapshots);
        _ = Snapshots.RunCommand.ExecuteAsync(null);
    }
    [ObservableProperty] public partial bool IsThemeMenuOpen { get; set; }

    public string BusyText => Jobs.FirstOrDefault(j => j.IsRunning) is { } job ? $"{job.BusyText}…" : "";
    public bool IsBusy => Jobs.Any(j => j.IsRunning);

    /// <summary>The Laser Show lights move: that theme is on screen, animations are on, and Windows allows them.</summary>
    public bool LightsOn => _themes.Showing.IsAnimated && _settings.Current.ThemeAnimations && SystemParameters.ClientAreaAnimation;

    /// <summary>The theme button shows the theme that's set: a monitor, a sun, a moon or a palette.</summary>
    public string ThemeGlyph => _themes.Selected switch
    {
        AppTheme.System => Glyphs.Monitor,
        AppTheme.Light => Glyphs.Sun,
        AppTheme.Dark => Glyphs.Moon,
        _ => Glyphs.Palette,
    };

    public string ThemeToolTip => _settings.Current.ColorThemes
        ? $"Theme: {ThemeManager.Info(_themes.Selected).Label}. Choose a theme (Ctrl+T)"
        : $"Theme: {ThemeManager.Info(_themes.Selected).Label}. Switch to {ThemeManager.Info(NextBasicTheme()).Label} (Ctrl+T)";

    public void Go(Page page)
    {
        var target = _pages[page];
        foreach (var item in MainPages.Concat(OtherPages)) item.IsSelected = item.Page == page;
        if (ReferenceEquals(CurrentPage, target)) return;
        CurrentPage = target;
        target.Shown();
        if (page == Page.Changelog) ChangelogOpened();
    }

    [RelayCommand] void GoTo(Page page) => Go(page);

    /// <summary>Ctrl+T and the theme button: the menu when color themes are on, otherwise the next of three.</summary>
    [RelayCommand]
    void ThemeButton()
    {
        if (_settings.Current.ColorThemes) { IsThemeMenuOpen = !IsThemeMenuOpen; return; }
        Settings.ChooseTheme(NextBasicTheme());
    }

    [RelayCommand]
    void PickTheme(AppTheme theme)
    {
        IsThemeMenuOpen = false;
        Settings.ChooseTheme(theme);
    }

    AppTheme NextBasicTheme() => _themes.Selected switch
    {
        AppTheme.System => AppTheme.Dark,
        AppTheme.Dark => AppTheme.Light,
        _ => AppTheme.System,
    };

    void ChangelogOpened()
    {
        OtherPages.First(p => p.Page == Page.Changelog).HasDot = false;
        if (_settings.Current.ChangelogSeen == AppInfo.Version) return;
        _settings.Current.ChangelogSeen = AppInfo.Version;
        _settings.Save();
    }

    /// <summary>Asked when the window closes. True: go ahead (stopping a running job first if asked to).</summary>
    public async Task<bool> CanClose()
    {
        if (!IsBusy) return true;
        bool ok = Snapshots.IsRunning
            ? await Dialogs.Ask("A snapshot is running", "Stop it and close Rewound? Nothing from this snapshot will be saved.", "Stop and close", "Keep going", danger: true)
            : await Dialogs.Ask("Your library is being checked", "Stop the check and close Rewound?", "Stop and close", "Keep going");
        if (!ok) return false;
        foreach (var job in Jobs) await job.StopAndWait();
        return true;
    }

    public void SaveWindow(double width, double height, bool maximized)
    {
        _settings.Current.WindowWidth = width;
        _settings.Current.WindowHeight = height;
        _settings.Current.WindowMaximized = maximized;
        _settings.SaveNow();
    }
}
