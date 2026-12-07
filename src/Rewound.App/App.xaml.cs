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
/// (with --page rewind: one picture per story page, named after the page), --step &lt;name&gt; (a setup step).
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? Option(string name) => Array.IndexOf(args, name) is int i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        var settings = new SettingsStore(Option("--settings"));
        var profile = new Profile(settings, Option("--data"));
        AppLog.Initialize(profile.DataFolder);
        AppLog.Info($"{AppInfo.Name} {AppInfo.Version} started.");
        DispatcherUnhandledException += (_, x) =>
        {
            AppLog.Error("Unexpected error.", x.Exception);
            x.Handled = true;
            MessageBox.Show($"Something went wrong: {x.Exception.Message}\n\nThe details are in the log.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        };

        var themes = new ThemeManager();
        var theme = Enum.TryParse<AppTheme>(Option("--theme"), true, out var t) ? t : settings.Current.Theme;
        themes.Apply(theme);

        var main = new MainViewModel(settings, themes, profile);
        var window = new MainWindow(main, themes, settings.Current);
        string? screenshot = Option("--screenshot");
        if (screenshot != null)
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
            window.WindowState = WindowState.Normal;
            window.Width = 1180;
            window.Height = 840;
            window.RememberSize = false;
        }
        MainWindow = window;
        // First run: setup, unless Rewound already has a profile here (then it isn't needed).
        bool firstRun = !settings.Current.SetupDone && !profile.Exists;
        if (!settings.Current.SetupDone && !firstRun) { settings.Current.SetupDone = true; settings.Save(); }
        main.Go(Enum.TryParse<Page>(Option("--page"), true, out var p) ? p : firstRun ? Page.Setup : settings.Current.StartPage);
        if (main.CurrentPage is SetupViewModel setup && Enum.TryParse<SetupStep>(Option("--step"), true, out var step) && setup.Steps.Any(s => s.Step == step))
            setup.GoToStep(step);
        window.Show();
        main.Status.Start();

        if (screenshot != null)
        {
            RewindView.Still = true;
            _ = SaveScreenshot(window, main, screenshot, Option("--story"));
        }
    }

    /// <summary>Waits for the page to settle (data loads, status probes), then saves the window's content as a PNG.</summary>
    static async Task SaveScreenshot(Window window, MainViewModel main, string file, string? story)
    {
        await Task.Delay(TimeSpan.FromSeconds(4));
        if (RewindView.Current is { } rewind) await Task.WhenAny(rewind.FirstShow, Task.Delay(TimeSpan.FromSeconds(20)));
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);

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
