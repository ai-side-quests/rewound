using System.Text.Json;
using System.Text.Json.Serialization;
using Rewound.App.Helpers;
using Rewound.Core.Diagnostics;

namespace Rewound.App.Services;

public enum AppTheme { System, Light, Dark, LaserShow, StageLights, NightDrive, Daydream, Vinyl, Cassette }

/// <summary>The window's pages. The first seven are Ctrl+1 to Ctrl+7, in this order.</summary>
/// <summary>The pages, in the order of their Ctrl+1… shortcuts (the Rewind page maps its own key presses this way).</summary>
public enum Page { Home, Rewind, Snapshots, Health, Playlists, Friends, Settings, Changelog, About, Setup }

/// <summary>
/// The app's own settings (not the profile's: those live in its database). Saved as JSON in
/// %APPDATA%\Rewound\settings.json as they change; a broken or missing file means the defaults.
/// </summary>
public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;
    /// <summary>Offer the six color themes beside Light and Dark.</summary>
    public bool ColorThemes { get; set; }
    /// <summary>Let an animated theme move (it never does while Windows has animations off).</summary>
    public bool ThemeAnimations { get; set; } = true;
    public Page StartPage { get; set; } = Page.Home;
    /// <summary>The profile's data folder. Null: Documents\Rewound.</summary>
    public string? DataFolder { get; set; }
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 840;
    public bool WindowMaximized { get; set; }
    /// <summary>The newest version whose Changelog this user has opened (the rail's dot).</summary>
    public string? ChangelogSeen { get; set; }
    /// <summary>First-run setup was finished or skipped (or wasn't needed: the profile was already there).</summary>
    public bool SetupDone { get; set; }
    /// <summary>Tray mode: Rewound starts with Windows in the notification area, and closing the window leaves it there.</summary>
    public bool TrayMode { get; set; }
    /// <summary>The "still running in the tray" notification was shown once.</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>Ask GitHub for a newer version on start and once a day (SPEC §3 Updates).</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Where the last check ended up after redirects (the repository may move). Null: the built-in URL.</summary>
    public string? UpdateUrl { get; set; }
    /// <summary>When GitHub was last asked.</summary>
    public DateTimeOffset? LastUpdateCheck { get; set; }
    /// <summary>The newest version a notification was shown for, so each new version is announced once.</summary>
    public string? UpdateNotified { get; set; }

    public static string DefaultDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppInfo.Name);

    [JsonIgnore] public string EffectiveDataFolder => string.IsNullOrWhiteSpace(DataFolder) ? DefaultDataFolder : DataFolder;

    /// <summary>Puts impossible values back to their defaults.</summary>
    public void Normalize()
    {
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!Enum.IsDefined(StartPage) || StartPage is Page.Changelog or Page.About or Page.Setup) StartPage = Page.Home;
        if (!ColorThemes && Theme > AppTheme.Dark) Theme = AppTheme.System;
        if (WindowWidth is < 1000 or > 10000 || double.IsNaN(WindowWidth)) WindowWidth = 1180;
        if (WindowHeight is < 700 or > 10000 || double.IsNaN(WindowHeight)) WindowHeight = 840;
    }
}

/// <summary>Loads and saves <see cref="AppSettings"/>. Saving is debounced so typing doesn't write on every key.</summary>
public sealed class SettingsStore
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    readonly Timer _debounce;

    public SettingsStore(string? path = null)
    {
        FilePath = path ?? Path.Combine(AppInfo.SettingsFolder, "settings.json");
        Current = Load(FilePath);
        _debounce = new Timer(_ => SaveNow());
    }

    public string FilePath { get; }
    public AppSettings Current { get; }

    /// <summary>Saves in a moment (after the last of several quick changes).</summary>
    public void Save() => _debounce.Change(400, Timeout.Infinite);

    public void SaveNow()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            lock (Json) File.WriteAllText(temp, JsonSerializer.Serialize(Current, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't save the settings to {FilePath}.", e);
        }
    }

    static AppSettings Load(string path)
    {
        AppSettings settings;
        try
        {
            settings = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't read the settings in {path}; using the defaults.", e);
            settings = new();
        }
        settings.Normalize();
        return settings;
    }
}
