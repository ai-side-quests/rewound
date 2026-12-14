using Microsoft.Web.WebView2.Core;

namespace Rewound.App.Services;

/// <summary>What Rewound's web views share: one browser environment, its data kept with Rewound's local app data
/// (not next to the exe).</summary>
public static class WebViews
{
    static Task<CoreWebView2Environment>? _environment;

    public static Task<CoreWebView2Environment> Environment() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null,
            Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Rewound", "WebView2"));

    /// <summary>The app's Web folder, served under <paramref name="host"/> and nothing else: no other site, no new
    /// windows, no browser menus or keys.</summary>
    public static void Lock(CoreWebView2 core, string host)
    {
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsWebMessageEnabled = true;
        core.SetVirtualHostNameToFolderMapping(host, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, n) =>
        {
            if (!n.Uri.StartsWith($"https://{host}/", StringComparison.OrdinalIgnoreCase)) n.Cancel = true;
        };
        core.NewWindowRequested += (_, n) => n.Handled = true;
    }
}
