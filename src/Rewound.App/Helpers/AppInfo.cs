using System.Reflection;

namespace Rewound.App.Helpers;

/// <summary>What the app is called and which version this is: shown in the rail, About and the log.</summary>
public static class AppInfo
{
    public const string Name = "Rewound";
    public const string Tagline = "Like Spotify Wrapped, but without the Spotify.";
    public const string Description =
        "Rewound turns your iPhone and iTunes play counts into a year in music: top songs, artists and albums, your " +
        "year month by month, new discoveries and more. It reads your phone and never writes to it, and it keeps " +
        "everything on this PC.";
    public const string Author = "Kyle Teuton";
    public const string License = "MIT License";
    public const string RepoUrl = "https://github.com/ai-side-quests/rewound";

    static readonly Assembly Me = typeof(AppInfo).Assembly;

    /// <summary>"0.2.0" (no build metadata).</summary>
    public static string Version { get; } =
        (Me.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    public static string VersionLabel => $"v{Version}";

    /// <summary>The folder for the app's own settings (not the profile's data).</summary>
    public static string SettingsFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);
}

/// <summary>Segoe Fluent Icons code points used in code (XAML writes them as &amp;#xE80F; and so on).</summary>
public static class Glyphs
{
    public const string Home = "";
    public const string Rewind = "";
    public const string Camera = "";
    public const string Health = "";
    public const string Playlists = "";
    public const string Friends = "";
    public const string Settings = "";
    public const string List = "";
    public const string Info = "";
    public const string Monitor = "";
    public const string Sun = "";
    public const string Moon = "";
    public const string Palette = "";
    public const string Check = "";
    public const string Warning = "";
    public const string Error = "";
    public const string Phone = "";
    public const string Music = "";
    public const string Folder = "";
}
