using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Rewound.Core.Diagnostics;

namespace Rewound.App.Services;

/// <summary>One theme: its palette file, whether it's dark, and five colors that stand for it in menus.</summary>
public sealed record ThemeInfo(AppTheme Theme, string Label, string? File, bool IsDark, bool IsAnimated, params string[] Swatches)
{
    public bool IsColorTheme => Theme > AppTheme.Dark;
}

/// <summary>
/// Puts a theme's palette (Themes\*.xaml) into the app's resources in place of the last one. Every color in the
/// window is a DynamicResource, so the window follows at once. Follow Windows tracks the Windows app theme live.
/// </summary>
public sealed class ThemeManager
{
    public static readonly IReadOnlyList<ThemeInfo> Themes =
    [
        new(AppTheme.System, "Follow Windows", null, false, false),
        new(AppTheme.Light, "Light", "Light", false, false),
        new(AppTheme.Dark, "Dark", "Dark", true, false),
        new(AppTheme.LaserShow, "Laser Show", "LaserShow", true, true, "#030608", "#14303A", "#6FC3DF", "#E6FFFF", "#F08A1F"),
        new(AppTheme.StageLights, "Stage Lights", "StageLights", true, false, "#12181C", "#182126", "#EE5F56", "#DDEAF2", "#98D2D3"),
        new(AppTheme.NightDrive, "Night Drive", "NightDrive", true, false, "#0D1723", "#385A75", "#4085A6", "#E1FFFF", "#EC6C2E"),
        new(AppTheme.Daydream, "Daydream", "Daydream", false, false, "#102236", "#76B6DA", "#BDECFF", "#FFFFFF", "#1673B5"),
        new(AppTheme.Vinyl, "Vinyl", "Vinyl", true, false, "#240804", "#C4773F", "#E05F1D", "#FBFCB6", "#06131B"),
        new(AppTheme.Cassette, "Cassette", "Cassette", true, false, "#43423E", "#E4DD8C", "#ECC67B", "#E3E4DC", "#79C3DC"),
    ];

    const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public ThemeManager()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && Selected == AppTheme.System)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(AppTheme.System));
        };
    }

    /// <summary>The theme chosen (may be Follow Windows).</summary>
    public AppTheme Selected { get; private set; } = AppTheme.System;

    /// <summary>The theme on screen (never Follow Windows).</summary>
    public ThemeInfo Showing { get; private set; } = Themes[1];

    public event EventHandler? Changed;

    public static ThemeInfo Info(AppTheme theme) => Themes.First(t => t.Theme == theme);

    public void Apply(AppTheme theme)
    {
        Selected = theme;
        var showing = Info(theme == AppTheme.System ? (WindowsIsDark() ? AppTheme.Dark : AppTheme.Light) : theme);
        var palette = new ResourceDictionary { Source = new Uri($"/Rewound;component/Themes/{showing.File}.xaml", UriKind.Relative) };

        var merged = Application.Current.Resources.MergedDictionaries;
        int at = merged.ToList().FindIndex(d => Themes.Any(t => t.File != null && d.Source?.OriginalString.EndsWith($"/{t.File}.xaml") == true));
        if (at >= 0) merged[at] = palette;
        else merged.Insert(0, palette);

        Showing = showing;
        foreach (Window w in Application.Current.Windows) SetTitleBar(w);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Dark title bar in dark themes (Windows 10 2004 and later; ignored elsewhere).</summary>
    public void SetTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = Showing.IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    /// <summary>The palette colors as CSS custom properties, for the HTML pages.</summary>
    /// <summary>
    /// The theme for the Rewind pages (WebView2): the frame's colors as CSS values, whether it's dark, and whether
    /// to draw the Laser Show grid. Pushed to the page at load and on every theme change.
    /// </summary>
    public Dictionary<string, object> WebTheme(bool motion)
    {
        var r = Application.Current.Resources;
        Color? Get(string key) => r[key] is SolidColorBrush b ? b.Color : null;
        static string Css(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"rgba({c.R}, {c.G}, {c.B}, {c.A / 255.0:0.###})";
        var vars = new Dictionary<string, string>
        {
            ["bg"] = Css(WebBackground()),
            ["surface"] = Css(Get("Surface") ?? Colors.White),
            ["surfaceAlt"] = Css(Get("SurfaceAlt") ?? Colors.White),
            ["border"] = Css(Get("Border") ?? Colors.Gray),
            ["text"] = Css(Get("TextPrimary") ?? Colors.Black),
            ["muted"] = Css(Get("TextSecondary") ?? Colors.Gray),
            ["accent"] = Css(Get("Accent") ?? Colors.SteelBlue),
            ["accentText"] = Css(Get("TextOnAccent") ?? Colors.White),
        };
        return new() { ["type"] = "theme", ["vars"] = vars, ["dark"] = Showing.IsDark, ["grid"] = Showing.Theme == AppTheme.LaserShow, ["motion"] = motion };
    }

    /// <summary>The window's background as one color (Laser Show's is a grid brush, so it keeps a solid one too).</summary>
    public static Color WebBackground()
    {
        var r = Application.Current.Resources;
        return r["WindowBackground"] is SolidColorBrush b ? b.Color
            : r["WindowBackgroundSolid"] is SolidColorBrush s ? s.Color
            : r["NavBackground"] is SolidColorBrush n ? n.Color : Colors.Black;
    }

    static bool WindowsIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Error("Couldn't read the Windows app theme; using light.", e);
            return false;
        }
    }

    const int DwmUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
