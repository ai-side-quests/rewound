using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rewound.App.Helpers;
using Rewound.App.Services;
using Rewound.App.ViewModels;
using Rewound.App.Views;
using Rewound.Core.Diagnostics;

namespace Rewound.App;

/// <summary>
/// Starts Rewound: settings, theme, log, then the window. Command line (for testing and screenshots):
/// --data &lt;folder&gt;, --settings &lt;file&gt;, --page &lt;name&gt;, --theme &lt;name&gt;, --screenshot &lt;png&gt; (save
/// a picture of the window and close; the window opens off screen and never takes the focus), --story &lt;ids|all&gt;
/// (with --page rewind: one picture per story page, named after the page), --step &lt;name&gt; (a setup step),
/// --size &lt;W&gt;x&lt;H&gt; (the screenshot window's size), --scroll end (the page scrolled to its end),
/// --all-time (with --page rewind: the all-time view),
/// --share &lt;folder&gt; (with --page rewind: every share image, both sizes, saved in the folder),
/// --share-panel story|square (with --page rewind or friends: the share panel open).
/// On the Friends page, --share saves the comparison cards the share panel draws.
/// --slow-itunes (with --screenshot): show the "iTunes takes about 5 minutes to open" warning as if it applied.
/// --update &lt;version&gt; (with --screenshot): show that version as available, without asking GitHub.
/// --updated: an update was just installed (the installer reopens Rewound with it): open on the Changelog.
/// --reopened: it was opened as administrator and started itself again as a normal program (Elevation).
/// --tray: started with Windows; in tray mode the window stays hidden until the tray icon is clicked.
/// --tray-mode on|off: turn tray mode (and starting with Windows) on or off for this copy, then quit without a
/// window. The installer's "Run Rewound in the system tray when Windows starts" checkbox uses it.
/// </summary>
public partial class App : Application
{
    SingleInstance? _instance;
    /// <summary>Held while Rewound runs, so the installer can ask for it to be closed first (AppMutex in rewound.iss).</summary>
    Mutex? _running;
    public const string RunningMutex = "Rewound-App-Running";
    TrayIcon? _tray;
    MainWindow? _window;
    MainViewModel? _main;
    SettingsStore? _settings;
    ThemeManager? _themes;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? Option(string name) => Array.IndexOf(args, name) is int i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        string? screenshot = Option("--screenshot");
        bool fromStartup = args.Contains(StartWithWindows.TrayArgument);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        if (screenshot != null && args.Contains("--slow-itunes")) WifiSyncCheck.Pretend = true;
        if (screenshot != null && Rewound.Core.Updates.UpdateCheck.ParseVersion(Option("--update")) is { } pretend)
            Updater.Pretend = new(pretend, $"v{pretend}", $"Rewound {pretend}", AppInfo.RepoUrl + "/releases",
                $"{AppInfo.RepoUrl}/releases/download/v{pretend}/Rewound-Setup-{pretend}.exe", $"Rewound-Setup-{pretend}.exe",
                54_321_000, null, DateTimeOffset.Now);
        var settings = _settings = new SettingsStore(Option("--settings"));
        if (screenshot is null && Option("--tray-mode") is "on" or "off")
        {
            ApplyTrayMode(settings, Option("--tray-mode") == "on");
            Shutdown();
            return;
        }
        string? stillAdministrator = null;
        if (screenshot is null && Elevation.ReopenNormally(args, out stillAdministrator)) { Shutdown(); return; }
        if (screenshot is null)
        {
            _running = new Mutex(false, RunningMutex);
            // Already running: that one shows its window (unless this is Windows starting us again), and this one ends.
            _instance = SingleInstance.Claim(settings.FilePath, signal: !fromStartup, () => Dispatcher.BeginInvoke(() => ShowWindow()));
            if (_instance is null) { Shutdown(); return; }
        }
        var profile = new Profile(settings, Option("--data"));
        AppLog.Initialize(profile.DataFolder);
        AppLog.Info($"{AppInfo.Name} {AppInfo.Version} started.");
        if (args.Contains(Elevation.ReopenedArgument)) AppLog.Info("It was opened as administrator, so it opened itself again as a normal program.");
        if (stillAdministrator != null) AppLog.Info($"Running as administrator: couldn't open as a normal program ({stillAdministrator}).");
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            ShowError(x.Exception);
        };

        var themes = _themes = new ThemeManager();
        var theme = Enum.TryParse<AppTheme>(Option("--theme"), true, out var t) ? t : settings.Current.Theme;
        themes.Apply(theme);

        var main = _main = new MainViewModel(settings, themes, profile, manageStartup: Option("--settings") is null && screenshot is null);
        var window = _window = new MainWindow(main, themes, settings.Current);
        window.Closed += (_, _) => Shutdown();
        if (screenshot != null)
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
            window.WindowState = WindowState.Normal;
            // --size WxH: a taller window shows more of a long page.
            var size = Option("--size")?.Split('x') is [var w, var h] && double.TryParse(w, out var sw) && double.TryParse(h, out var sh) ? (sw, sh) : (1180, 840);
            window.Width = size.Item1;
            window.Height = size.Item2;
            window.RememberSize = false;
        }
        MainWindow = window;
        // First run: setup, unless Rewound already has a profile here (then it isn't needed).
        bool firstRun = !settings.Current.SetupDone && !profile.Exists;
        if (!settings.Current.SetupDone && !firstRun) { settings.Current.SetupDone = true; settings.Save(); }
        main.Go(Enum.TryParse<Page>(Option("--page"), true, out var p) ? p
            : firstRun ? Page.Setup
            : args.Contains("--updated") ? Page.Changelog
            : settings.Current.StartPage);
        if (main.CurrentPage is RewindViewModel all && args.Contains("--all-time")) all.IsAllTime = true;
        if (main.CurrentPage is SetupViewModel setup && Enum.TryParse<SetupStep>(Option("--step"), true, out var step) && setup.Steps.Any(s => s.Step == step))
            setup.GoToStep(step);

        if (screenshot != null)
        {
            window.Show();
            main.Status.Start();
            main.Updates.ShowPretend();
            RewindView.Still = true;
            _ = SaveScreenshot(window, main, screenshot, Option("--story"), Option("--scroll") == "end", Option("--share"), Option("--share-panel"));
            return;
        }

        window.HideOnClose = () => _tray != null;
        window.HiddenToTray += (_, _) => HiddenToTray();
        main.TrayModeChanged += (_, on) => { if (on) AddTray(); else RemoveTray(); };
        main.Updates.RunInstaller = RunInstaller;
        main.Updates.Notify = (title, text) =>
        {
            if (_tray is null) return false;
            _tray.Notify(title, text, () => ShowWindow(Page.Settings));
            return true;
        };
        main.Status.PropertyChanged += (_, x) => { if (x.PropertyName == nameof(StatusMonitor.LastSnapshotText)) UpdateTip(); };
        main.PropertyChanged += (_, x) => { if (x.PropertyName == nameof(MainViewModel.IsBusy)) UpdateTip(); };

        if (settings.Current.TrayMode)
        {
            AddTray();
            // The exe may have moved since tray mode was turned on: point Windows at this one.
            if (Option("--settings") is null && !StartWithWindows.IsSet) StartWithWindows.Set(true);
        }
        // Started with Windows in tray mode: only the icon, until it's clicked.
        if (fromStartup && _tray != null && !firstRun) main.Status.Background = true;
        else window.Show();
        main.Status.Start();
        main.Automation.Start();
        main.Updates.Start();
    }

    /// <summary>
    /// For the installer: the same as the Settings switch (the setting, and the Run value pointing at this exe),
    /// without opening anything. The next start picks up the tray icon.
    /// </summary>
    static void ApplyTrayMode(SettingsStore settings, bool on)
    {
        if (!StartWithWindows.Set(on)) return;
        settings.Current.TrayMode = on;
        settings.Save();
    }

    bool _showingError;
    readonly HashSet<string> _shownErrors = [];

    /// <summary>
    /// An error nothing else caught: logged, and shown in one box at a time. While a box is open the app keeps
    /// running (timers fire), so another error waits in the log instead of stacking a second box on the first, and
    /// the same error is only shown once.
    /// </summary>
    void ShowError(Exception e)
    {
        string text = Problems.Describe(e);
        bool seen = !_shownErrors.Add(text);
        AppLog.Error(seen ? $"Unexpected error, again: {text}" : "Unexpected error.", seen ? null : e);
        if (seen || _showingError) return;
        _showingError = true;
        try
        {
            string message = Problems.IsDotNetUpdated(e) ? text : $"Something went wrong: {text}\n\nThe details are in the log.";
            MessageBox.Show(message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _showingError = false; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _main?.Automation.Stop();
        _main?.Updates.Stop();
        _tray?.Dispose();
        _instance?.Dispose();
        _running?.Dispose();
        base.OnExit(e);
    }

    // ------------------------------------------------------------------ tray mode

    void AddTray()
    {
        if (_tray != null || _main is null) return;
        _tray = new TrayIcon(TrayTip())
        {
            Menu = TrayMenu,
            Dark = () => _themes?.Showing.IsDark ?? false,
        };
        _tray.Clicked += (_, _) => ShowWindow();
        _main.Automation.Notify = (title, text, page) => _tray?.Notify(title, text, () => ShowWindow(page));
    }

    void RemoveTray()
    {
        if (_tray is null || _main is null) return;
        _main.Automation.Notify = null;
        _tray.Dispose();
        _tray = null;
        // Without the icon there'd be no way back to a hidden window.
        if (_window is { IsVisible: false }) ShowWindow();
    }

    IReadOnlyList<TrayMenuItem> TrayMenu()
    {
        if (_main is null) return [];
        var main = _main;
        return
        [
            new("Open Rewound", () => ShowWindow(), IsDefault: true),
            new(main.Snapshots.IsRunning ? "Taking a snapshot…" : "Take a snapshot now", () => { ShowWindow(); main.TakeSnapshot(); }, Enabled: !main.Snapshots.IsRunning),
            new("Your Rewind", () => ShowWindow(Page.Rewind)),
            .. main.Updates.Available is { } update
                ? new[] { new TrayMenuItem($"Update to {update.Version.ToString(3)}…", () => ShowWindow(Page.Settings)) }
                : [],
            TrayMenuItem.Separator,
            new("Quit Rewound", Quit),
        ];
    }

    string TrayTip() => _main is null ? AppInfo.Name
        : _main.IsBusy ? $"{AppInfo.Name}: {_main.BusyText.ToLowerInvariant()}"
        : $"{AppInfo.Name}\n{_main.Status.LastSnapshotText}";

    void UpdateTip()
    {
        if (_tray != null) _tray.Tip = TrayTip();
    }

    /// <summary>Brings the window up (from the tray, or from a second start), on <paramref name="page"/> if given.</summary>
    void ShowWindow(Page? page = null)
    {
        if (_window is null || _main is null) return;
        if (!_window.IsVisible)
        {
            _window.Show();
            _main.Status.Background = false;
            _main.Status.Refresh();
            if (page is null) _main.RefreshPage();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (page is { } p) _main.Go(p);
    }

    void HiddenToTray()
    {
        if (_main is null || _settings is null) return;
        _main.Status.Background = true;
        // The Rewind pages run a browser engine; a hidden window doesn't need it.
        if (_main.CurrentPage is RewindViewModel) _main.Go(Page.Home);
        if (!_settings.Current.TrayHintShown)
        {
            _tray?.Notify("Rewound is still running",
                "It's in the notification area, ready to take a snapshot when your iPhone connects. Right-click its icon to quit.",
                () => ShowWindow());
            _settings.Current.TrayHintShown = true;
            _settings.Save();
        }
    }

    /// <summary>
    /// Runs the downloaded installer (the updater's Install update) and closes Rewound so it can be replaced. Setup
    /// asks Windows for admin rights itself, installs quietly with only its progress window, and opens Rewound again
    /// with --updated (rewound.iss). The running mutex is let go first: setup won't start while Rewound holds it.
    /// </summary>
    bool RunInstaller(string installer)
    {
        _settings?.SaveNow();
        _running?.Dispose();
        _running = null;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(installer, "/SILENT /NORESTART") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error($"Couldn't start the installer {installer}.", e);
            _running = new Mutex(false, RunningMutex);
            return false;
        }
        if (_window != null) _window.Quitting = true;
        Shutdown();
        return true;
    }

    void Quit()
    {
        if (_window is null) return;
        _window.Quitting = true;
        // A job is running: the window asks first, so it has to be on screen. Otherwise just end (the window
        // may never have been shown, and closing one that wasn't doesn't end the app).
        if (_main?.IsBusy == true) { ShowWindow(); _window.Close(); }
        else Shutdown();
    }

    /// <summary>Waits for the page to settle (data loads, status probes), then saves the window's content as a PNG.</summary>
    static (SharePanel Panel, System.Windows.Input.ICommand Open)? SharePanelOf(PageViewModel? page) => page switch
    {
        RewindViewModel { Report: not null } r => (r.Share, r.OpenShareCommand),
        FriendsViewModel f when f.OpenShareCommand.CanExecute(null) => (f.Share, f.OpenShareCommand),
        _ => null,
    };

    static async Task OpenSharePanel(SharePanel panel, System.Windows.Input.ICommand open, ShareFormat format)
    {
        panel.Formats.First(f => f.Value == format).IsSelected = true;
        open.Execute(null);
        for (int i = 0; i < 300 && (panel.IsDrawing || panel.Cards.Count == 0); i++) await Task.Delay(100);
    }

    static async Task SaveScreenshot(Window window, MainViewModel main, string file, string? story, bool scrollToEnd, string? share, string? sharePanel = null)
    {
        await Task.Delay(TimeSpan.FromSeconds(4));
        if (RewindView.Current is { } rewind) await Task.WhenAny(rewind.FirstShow, Task.Delay(TimeSpan.FromSeconds(20)));
        if (scrollToEnd && FindScroller(window) is { } scroller) scroller.ScrollToEnd();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);

        if (sharePanel != null && SharePanelOf(main.CurrentPage) is var (panel, open))
        {
            await OpenSharePanel(panel, open, sharePanel == "square" ? ShareFormat.Square : ShareFormat.Story);
            await Task.Delay(500);
        }

        if (share != null && main.CurrentPage is FriendsViewModel friends && friends.OpenShareCommand.CanExecute(null))
        {
            Directory.CreateDirectory(share);
            foreach (var format in Enum.GetValues<ShareFormat>())
            {
                await OpenSharePanel(friends.Share, friends.OpenShareCommand, format);
                foreach (var card in friends.Share.Cards)
                    await File.WriteAllBytesAsync(Path.Combine(share, $"{card.Spec.Key}-{format.ToString().ToLowerInvariant()}.png"), card.Png);
                friends.Share.CloseCommand.Execute(null);
            }
        }

        if (share != null && main.CurrentPage is RewindViewModel { Report: { } report })
        {
            Directory.CreateDirectory(share);
            using var renderer = new ShareRenderer();
            foreach (var format in Enum.GetValues<ShareFormat>())
                foreach (var card in ShareRenderer.CardsFor(report))
                    if (await renderer.Render(card.Id, format, report) is { } png)
                        await File.WriteAllBytesAsync(Path.Combine(share, $"{card.Id}-{format.ToString().ToLowerInvariant()}.png"), png);
        }

        if (story != null && RewindView.Current is { } view && main.CurrentPage is RewindViewModel vm)
        {
            var ids = story == "all" ? vm.PageIds : story.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileNameWithoutExtension(file));
            foreach (var id in ids)
            {
                await Task.WhenAny(view.Go(id), Task.Delay(TimeSpan.FromSeconds(5)));
                await Task.Delay(300);
                await Save(await Render(window), $"{stem}-{id}.png");
            }
        }
        else await Save(await Render(window), file);
        window.Close();
    }

    /// <summary>The page's scroll area: the first ScrollViewer that can scroll, depth first.</summary>
    static System.Windows.Controls.ScrollViewer? FindScroller(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.ScrollViewer { ScrollableHeight: > 0 } found) return found;
            if (FindScroller(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>The window's content as a bitmap, with the Rewind web view drawn in (a bitmap render leaves it blank).</summary>
    static async Task<BitmapSource> Render(Window window)
    {
        var content = (FrameworkElement)window.Content;
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        int w = (int)(content.ActualWidth * scale), h = (int)(content.ActualHeight * scale);
        var bmp = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(content);
        if (RewindView.Current is not { } view || await view.CaptureAsync() is not { } png) return bmp;

        var web = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(bmp, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawImage(web, view.WebBounds(content));
        }
        var all = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        all.Render(visual);
        return all;
    }

    static Task Save(BitmapSource image, string file)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(file)) png.Save(stream);
        return Task.CompletedTask;
    }
}
