using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Rewound.App.Services;
using Rewound.App.ViewModels;
using Rewound.Core.Diagnostics;

namespace Rewound.App.Views;

/// <summary>
/// Hosts the Rewind story pages (Web\rewind.html) in WebView2. The page is served from the app's own folder under a
/// made-up host name; it can't go anywhere else, open windows or show the browser's menus. It talks to the view
/// model in JSON messages both ways.
/// </summary>
public partial class RewindView : UserControl
{
    const string Host = "rewind.rewound.example";
    /// <summary>Narrower than this, Refresh and Save a copy show only their icons, so the year and All time stay visible.</summary>
    const double RoomForButtonText = 900;
    static readonly string StartUrl = $"https://{Host}/rewind.html";

    RewindViewModel? _vm;
    bool _ready, _shown;
    readonly TaskCompletionSource _firstShow = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource? _nextShow;

    public RewindView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, e) => RefreshText.Visibility = SaveText.Visibility = e.NewSize.Width < RoomForButtonText ? Visibility.Collapsed : Visibility.Visible;
        DataContextChanged += (_, _) => Attach(DataContext as RewindViewModel);
    }

    /// <summary>The Rewind page on screen, if any (screenshots use it).</summary>
    public static RewindView? Current { get; private set; }

    /// <summary>Screenshots: no animations, so a capture shows finished pages.</summary>
    public static bool Still { get; set; }

    /// <summary>Finishes once the page shows something (a report or a note).</summary>
    public Task FirstShow => _firstShow.Task;

    void Attach(RewindViewModel? vm)
    {
        if (_vm != null)
        {
            _vm.PageMessageChanged -= OnPageMessage;
            _vm.ThemeChanged -= OnTheme;
            _vm.Share.PropertyChanged -= OnShare;
        }
        _vm = vm;
        if (vm is null) return;
        vm.PageMessageChanged += OnPageMessage;
        vm.ThemeChanged += OnTheme;
        vm.Share.PropertyChanged += OnShare;
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Current = this;
        if (Web.CoreWebView2 != null) return;
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            SetBackground();
            await Web.EnsureCoreWebView2Async(await WebViews.Environment());
        }
        catch (Exception x) when (x is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error("WebView2 couldn't start, so the Rewind pages can't show.", x);
            Web.Visibility = Visibility.Collapsed;
            NoRuntime.Visibility = Visibility.Visible;
            _firstShow.TrySetResult();
            return;
        }
        if (!IsLoaded || Web.CoreWebView2 is not { } core) return;   // left the page while it started

        // Browser keys are off, so Ctrl+1–8, Ctrl+T and the rest go to the window.
        WebViews.Lock(core, Host);
        core.Settings.AreDevToolsEnabled = System.Diagnostics.Debugger.IsAttached;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, p) =>
        {
            AppLog.Error($"The Rewind page's web process stopped ({p.ProcessFailedKind}); reloading it.");
            _ready = false;
            if (p.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited) core.Reload();
        };
        core.Navigate(StartUrl);
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (Current == this) Current = null;
        if (_vm?.Share.IsOpen == true) _vm.Share.CloseCommand.Execute(null);
        Attach(null);
        _ready = false;
        // Don't take the keyboard focus away with it: hand it back to the window first.
        if (Web.IsKeyboardFocusWithin && Window.GetWindow(this) is { } window) window.Focus();
        Web.Dispose();
    }

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json = e.WebMessageAsJson;
        if (json.Contains("\"type\":\"ready\""))
        {
            _ready = true;
            Post(_vm?.ThemeMessage(!Still && SystemParameters.ClientAreaAnimation));
            Post(_vm?.PageMessage);
            return;
        }
        if (json.Contains("\"type\":\"shown\""))
        {
            if (!_shown)
            {
                _shown = true;
                UpdateVisibility();
                Web.Focus();
            }
            _firstShow.TrySetResult();
            _nextShow?.TrySetResult();
            return;
        }
        _vm?.Received(json);
    }

    void OnPageMessage(object? sender, EventArgs e) => Post(_vm?.PageMessage);

    void OnTheme(object? sender, EventArgs e)
    {
        SetBackground();
        Post(_vm?.ThemeMessage(!Still && SystemParameters.ClientAreaAnimation));
    }

    void OnShare(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SharePanel.IsOpen)) return;
        UpdateVisibility();
        if (_vm?.Share.IsOpen == false && _shown) Web.Focus();
    }

    // Hidden until the page has drawn something, so it never flashes white; and while share images are open.
    void UpdateVisibility() => Web.Visibility = _shown && _vm?.Share.IsOpen != true ? Visibility.Visible : Visibility.Hidden;

    void SetBackground()
    {
        var c = ThemeManager.WebBackground();
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
    }

    void Post(string? json)
    {
        if (!_ready || json is null || Web.CoreWebView2 is null) return;
        Web.CoreWebView2.PostWebMessageAsJson(json);
    }

    /// <summary>Shows one story page; finishes when it's on screen (screenshots).</summary>
    public Task Go(string pageId)
    {
        _nextShow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(System.Text.Json.JsonSerializer.Serialize(new { type = "go", page = pageId }));
        return _nextShow.Task;
    }

    /// <summary>A picture of the web view as it is now, as PNG bytes (screenshots).</summary>
    public async Task<byte[]?> CaptureAsync()
    {
        if (Web.CoreWebView2 is null || !Web.IsVisible) return null;
        using var stream = new MemoryStream();
        await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        return stream.ToArray();
    }

    /// <summary>Where the web view is, relative to <paramref name="ancestor"/> (screenshots).</summary>
    public Rect WebBounds(Visual ancestor) =>
        Web.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, Web.ActualWidth, Web.ActualHeight));

    void OnGetRuntime(object sender, RoutedEventArgs e) => Shell.Open("https://developer.microsoft.com/microsoft-edge/webview2/");
}
