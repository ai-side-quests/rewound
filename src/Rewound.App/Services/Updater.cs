using System.Net;
using System.Net.Http;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Helpers;
using Rewound.Core.Diagnostics;
using Rewound.Core.Updates;

namespace Rewound.App.Services;

/// <summary>
/// Keeps Rewound up to date (SPEC §3 Updates): asks GitHub for the latest release when the app starts and once a
/// day after, says so (a notification from the tray icon, a dot on Settings and its Updates card), and when the user
/// clicks Install update, downloads the installer, checks it and runs it. Nothing installs without that click.
/// </summary>
public sealed partial class Updater : ObservableObject
{
    static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20), Every = TimeSpan.FromHours(1), Daily = TimeSpan.FromHours(24);
    static readonly HttpClient Http = CreateClient();

    readonly SettingsStore _settings;
    readonly Dialogs _dialogs;
    readonly DispatcherTimer _timer = new();
    CancellationTokenSource? _download;
    /// <summary>The checked installer for <see cref="Available"/>, once downloaded.</summary>
    string? _downloaded;
    bool _checkedThisRun;

    public Updater(SettingsStore settings, Dialogs dialogs)
    {
        _settings = settings;
        _dialogs = dialogs;
        _timer.Tick += (_, _) => Tick();
        UpdateStatus();
    }

    /// <summary>Where installers are downloaded: a folder of Rewound's own in the user's temp folder.</summary>
    public static string DownloadFolder { get; } = Path.Combine(Path.GetTempPath(), "Rewound-Update");

    /// <summary>For screenshots: the release a check "finds", without asking GitHub.</summary>
    public static ReleaseInfo? Pretend { get; set; }

    /// <summary>What Rewound is busy with (a snapshot, a health check), or null: an update waits for it.</summary>
    public Func<string?>? BusyWith { get; set; }

    /// <summary>Runs the downloaded installer and closes Rewound (set by the app). False: it didn't start.</summary>
    public Func<string, bool>? RunInstaller { get; set; }

    /// <summary>Shows a notification (from the tray icon). False: there's no icon to show it from.</summary>
    public Func<string, string, bool>? Notify { get; set; }

    /// <summary>A newer release that can be installed, or null.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsAvailable), nameof(AvailableTitle), nameof(AvailableDetail))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial ReleaseInfo? Available { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CheckNowCommand))] public partial bool IsChecking { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(CheckNowCommand))] public partial bool IsDownloading { get; set; }
    /// <summary>The download, 0 to 100.</summary>
    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial string MessageTone { get; set; } = "info";
    [ObservableProperty] public partial string StatusText { get; set; } = "";

    public bool IsAvailable => Available != null;
    public bool HasMessage => Message.Length > 0;
    public string AvailableTitle => Available is { } r ? $"Rewound {Short(r.Version)} is available" : "";
    public string AvailableDetail => Available is not { } r ? "" : string.Join(" · ",
        new[]
        {
            $"You have {AppInfo.Version}",
            r.Published is { } p ? $"Released {p.LocalDateTime:MM/dd/yyyy}" : null,
            r.Size > 0 ? $"About {Math.Max(1, (int)Math.Round(r.Size / 1_048_576.0))} MB" : null,
        }.Where(x => x != null));

    /// <summary>The "Check for updates automatically" switch.</summary>
    public bool AutoCheck
    {
        get => _settings.Current.CheckForUpdates;
        set
        {
            if (_settings.Current.CheckForUpdates == value) return;
            _settings.Current.CheckForUpdates = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Starts the checks: one shortly after start, then once a day (looked at hourly, so sleep doesn't skip one).</summary>
    public void Start()
    {
        CleanDownloads();
        _timer.Interval = FirstCheck;
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _download?.Cancel();
    }

    /// <summary>For screenshots: shows <see cref="Pretend"/> as found.</summary>
    public void ShowPretend()
    {
        if (Pretend != null) Available = Pretend;
    }

    void Tick()
    {
        _timer.Interval = Every;
        if (!AutoCheck || IsChecking || IsDownloading) return;
        bool due = !_checkedThisRun || _settings.Current.LastUpdateCheck is not { } last || DateTimeOffset.Now - last >= Daily;
        _checkedThisRun = true;
        if (due) _ = Check(manual: false);
    }

    bool CanCheck() => !IsChecking && !IsDownloading;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    Task CheckNow() => Check(manual: true);

    async Task Check(bool manual)
    {
        if (IsChecking) return;
        IsChecking = true;
        if (manual) Message = "";
        UpdateStatus();
        try
        {
            ReleaseInfo? release;
            if (Pretend != null) release = Pretend;
            else
            {
                string url = UpdateCheck.IsApiUrl(_settings.Current.UpdateUrl) ? _settings.Current.UpdateUrl! : UpdateCheck.DefaultUrl;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var result = await UpdateCheck.Check(Http, url, timeout.Token);
                if (result.FinalUrl != url)
                {
                    AppLog.Info($"The update check was redirected to {result.FinalUrl}; asking there from now on.");
                    _settings.Current.UpdateUrl = result.FinalUrl == UpdateCheck.DefaultUrl ? null : result.FinalUrl;
                }
                release = result.Release;
            }
            _settings.Current.LastUpdateCheck = DateTimeOffset.Now;
            _settings.Save();

            var newer = UpdateCheck.IsNewer(release, AppInfo.Version) ? release : null;
            if (newer?.Version != Available?.Version) _downloaded = null;
            Available = newer;
            if (newer is null)
            {
                if (manual) Say($"You have the newest version of Rewound.", "good");
                return;
            }
            AppLog.Info($"Rewound {Short(newer.Version)} is available (this is {AppInfo.Version}).");
            if (manual) Message = "";
            Announce(newer);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or UpdateException)
        {
            string why = Why(e);
            AppLog.Info($"Couldn't check for updates: {why}");
            if (manual) Say($"Couldn't check for updates: {why}", "bad");
        }
        finally
        {
            IsChecking = false;
            UpdateStatus();
        }
    }

    /// <summary>One notification per version, from the tray icon if there is one (otherwise the Settings dot says it).</summary>
    void Announce(ReleaseInfo release)
    {
        string version = Short(release.Version);
        if (_settings.Current.UpdateNotified == version) return;
        if (Notify?.Invoke($"Rewound {version} is available", "Click to see what's new and install it.") != true) return;
        _settings.Current.UpdateNotified = version;
        _settings.Save();
    }

    bool CanInstall() => Available != null && !IsDownloading;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    async Task Install()
    {
        if (Available is not { } release) return;
        if (BusyWith?.Invoke() is { } busy)
        {
            Say($"Rewound is busy ({busy.TrimEnd('…').ToLowerInvariant()}). Install the update when that's done.", "warn");
            return;
        }
        string size = release.Size > 0 ? $" (about {Math.Max(1, (int)Math.Round(release.Size / 1_048_576.0))} MB)" : "";
        if (!await _dialogs.Ask($"Install Rewound {Short(release.Version)}?",
                $"Rewound downloads the installer from GitHub{size}, then closes while it installs. Windows asks whether to let it " +
                "make changes: click Yes. Rewound opens again when it's done. Your data and settings stay as they are.",
                "Install"))
            return;

        Message = "";
        if (_downloaded is null || !File.Exists(_downloaded))
        {
            IsDownloading = true;
            Progress = 0;
            UpdateStatus();
            using var cancel = _download = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            try
            {
                CleanDownloads();
                _downloaded = await UpdateCheck.Download(Http, release, DownloadFolder, new Progress<double>(p => Progress = p * 100), cancel.Token);
                AppLog.Info($"Downloaded {release.InstallerName} ({release.Size:N0} bytes{(release.Sha256 != null ? ", SHA-256 checked" : "")}).");
            }
            catch (OperationCanceledException) when (_cancelled)
            {
                Say("The download was cancelled.", "info");
                return;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or UpdateException or IOException or UnauthorizedAccessException)
            {
                AppLog.Error("The update didn't download.", e);
                Say($"The update didn't download: {Why(e)}", "bad");
                return;
            }
            finally
            {
                _download = null;
                _cancelled = false;
                IsDownloading = false;
                UpdateStatus();
            }
        }

        if (BusyWith?.Invoke() is { } nowBusy)
        {
            Say($"The update is downloaded. Rewound got busy meanwhile ({nowBusy.TrimEnd('…').ToLowerInvariant()}): click Install update when that's done.", "warn");
            return;
        }
        AppLog.Info($"Installing Rewound {Short(release.Version)}: running {_downloaded}.");
        if (RunInstaller?.Invoke(_downloaded) != true)
            Say("Windows didn't start the installer. The log has the details.", "bad");
    }

    /// <summary>The user cancelled the download (not the 15-minute limit).</summary>
    bool _cancelled;

    [RelayCommand]
    void CancelDownload()
    {
        if (_download is null) return;
        _cancelled = true;
        _download.Cancel();
    }

    [RelayCommand]
    void OpenReleasePage()
    {
        if (Available is { } r) Shell.Open(r.PageUrl);
    }

    [RelayCommand]
    void DismissMessage() => Message = "";

    void Say(string text, string tone)
    {
        MessageTone = tone;
        Message = text;
    }

    void UpdateStatus()
    {
        StatusText = IsChecking ? "Checking…"
            : IsDownloading ? "Downloading the update…"
            : _settings.Current.LastUpdateCheck is { } last ? $"You have {AppInfo.Version}. Last checked {last.LocalDateTime:MM/dd/yyyy h:mm tt}."
            : $"You have {AppInfo.Version}.";
    }

    static string Short(Version v) => v.ToString(3);

    static string Why(Exception e) => e switch
    {
        UpdateException => e.Message,
        OperationCanceledException => "GitHub took too long to answer.",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError } =>
            "this PC couldn't reach GitHub. Are you online?",
        _ => e.Message,
    };

    /// <summary>Old installers from earlier updates (one still running is in use and stays).</summary>
    static void CleanDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadFolder)) return;
            foreach (var file in Directory.EnumerateFiles(DownloadFolder))
                try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A plain client: only a generic User-Agent (GitHub's API needs one), nothing about the user or PC.</summary>
    static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.Name}/{AppInfo.Version}");
        return http;
    }
}
