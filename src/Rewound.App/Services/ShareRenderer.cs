using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Rewound.Core.Diagnostics;
using Rewound.Core.Wrapped;

namespace Rewound.App.Services;

public enum ShareFormat { Story, Square }

/// <summary>A Rewind share image: which card, its name in the app and in file names.</summary>
public sealed record ShareCardKind(string Id, string Title);

/// <summary>
/// Share images (SPEC §7): draws each card (Web\share.html) in a web view of its own, in a small window far off
/// screen that never shows or takes the focus, and captures it at its exact pixel size (1080 x 1920 or 1080 x 1080,
/// whatever the screen's scaling) through the browser's own screenshot call. One renderer draws one card at a time.
/// </summary>
public sealed class ShareRenderer : IDisposable
{
    const string Host = "share.rewound.example";
    static readonly JsonSerializerOptions Compact = new(WrappedBuilder.Json) { WriteIndented = false };

    public static readonly IReadOnlyList<ShareCardKind> Cards =
    [
        new("summary", "Summary"),
        new("songs", "Top songs"),
        new("artists", "Top artists"),
        new("genres", "Top genres"),
        new("months", "By month"),
    ];

    /// <summary>The cards for a report: the all-time one has no months.</summary>
    public static IEnumerable<ShareCardKind> CardsFor(object report) => report is AllTimeReport ? Cards.Where(c => c.Id != "months") : Cards;

    public static (int Width, int Height) Size(ShareFormat format) => format == ShareFormat.Story ? (1080, 1920) : (1080, 1080);

    Window? _window;
    WebView2? _web;
    Task? _starting;
    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource<bool>? _drawn;
    readonly SemaphoreSlim _one = new(1, 1);
    ShareFormat? _metrics;

    /// <summary>The card as PNG bytes, or null when there's nothing for it (no genres, say).</summary>
    /// <param name="card">The kind of card in share.js: a Rewind card (with a report) or "pair" / "group" (with a comparison).</param>
    public async Task<byte[]?> Render(string card, ShareFormat format, object data)
    {
        await _one.WaitAsync();
        try
        {
            await (_starting ??= Start());
            var core = _web!.CoreWebView2;
            var (w, h) = Size(format);
            if (_metrics != format)
            {
                await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",
                    JsonSerializer.Serialize(new { width = w, height = h, deviceScaleFactor = 1, mobile = false }));
                _metrics = format;
            }

            _drawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
            core.PostWebMessageAsJson(JsonSerializer.Serialize(
                new { type = "card", card, format = format == ShareFormat.Story ? "story" : "square", data }, Compact));
            if (await Task.WhenAny(_drawn.Task, Task.Delay(TimeSpan.FromSeconds(15))) != _drawn.Task)
                throw new TimeoutException("The share image didn't finish drawing.");
            if (!_drawn.Task.Result) return null;

            string result = await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot",
                JsonSerializer.Serialize(new { format = "png", fromSurface = true, clip = new { x = 0, y = 0, width = w, height = h, scale = 1 } }));
            using var doc = JsonDocument.Parse(result);
            return Convert.FromBase64String(doc.RootElement.GetProperty("data").GetString() ?? "");
        }
        finally { _one.Release(); }
    }

    async Task Start()
    {
        _web = new WebView2();
        _window = new Window
        {
            Title = "Rewound share images",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = 540,
            Height = 960,
            Content = _web,
        };
        _window.Show();
        await _web.EnsureCoreWebView2Async(await WebViews.Environment());
        var core = _web.CoreWebView2;
        WebViews.Lock(core, Host);
        core.WebMessageReceived += (_, e) =>
        {
            string json = e.WebMessageAsJson;
            if (json.Contains("\"type\":\"ready\"")) _ready.TrySetResult();
            else if (json.Contains("\"type\":\"drawn\"")) _drawn?.TrySetResult(json.Contains("\"ok\":true"));
        };
        core.ProcessFailed += (_, p) =>
        {
            AppLog.Error($"The share images' web process stopped ({p.ProcessFailedKind}).");
            _drawn?.TrySetException(new COMException("The share images' web process stopped."));
        };
        core.Navigate($"https://{Host}/share.html");
        if (await Task.WhenAny(_ready.Task, Task.Delay(TimeSpan.FromSeconds(20))) != _ready.Task)
            throw new TimeoutException("The share images' page didn't load.");
    }

    public void Dispose()
    {
        _web?.Dispose();
        _window?.Close();
        _web = null;
        _window = null;
    }
}
