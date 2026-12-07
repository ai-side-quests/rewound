using System.ComponentModel;
using System.Windows;
using Rewound.App.Services;
using Rewound.App.ViewModels;

namespace Rewound.App;

public partial class MainWindow : Window
{
    readonly MainViewModel _main;
    bool _closeConfirmed;

    public MainWindow(MainViewModel main, ThemeManager themes, AppSettings settings)
    {
        InitializeComponent();
        _main = main;
        DataContext = main;
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
        SourceInitialized += (_, _) => themes.SetTitleBar(this);
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage))
                Dispatcher.BeginInvoke(KeepKeyboard, System.Windows.Threading.DispatcherPriority.Loaded);
        };
    }

    /// <summary>
    /// After a page change the keyboard must still be in the window, or Ctrl+1–6 and Ctrl+T stop working. Leaving
    /// Rewind removes its web view, which may have had the focus; the window takes it back.
    /// </summary>
    void KeepKeyboard()
    {
        if (IsActive && !IsKeyboardFocusWithin) Focus();
    }

    /// <summary>False for a screenshot run, so its off-screen size isn't remembered.</summary>
    public bool RememberSize { get; set; } = true;

    protected override async void OnClosing(CancelEventArgs e)
    {
        // A job is running: ask first, and close again afterwards (never from inside this call).
        if (!_closeConfirmed && _main.IsBusy)
        {
            e.Cancel = true;
            if (!await _main.CanClose()) return;
            _closeConfirmed = true;
            _ = Dispatcher.BeginInvoke(Close);
            return;
        }
        _main.Status.Stop();
        if (RememberSize)
        {
            var size = WindowState == WindowState.Normal ? new Size(Width, Height) : RestoreBounds.Size;
            _main.SaveWindow(size.Width, size.Height, WindowState == WindowState.Maximized);
        }
        base.OnClosing(e);
    }
}
