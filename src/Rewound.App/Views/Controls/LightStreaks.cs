using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Rewound.App.Views.Controls;

/// <summary>
/// Laser Show's moving lights: now and then a short streak of light runs along one line of the 40-unit grid the
/// theme draws as the window background, fading in from its tail. It sits behind the page, so the lights pass
/// under the glass cards. Empty and still unless <see cref="IsRunning"/> is true.
/// </summary>
public sealed class LightStreaks : Canvas
{
    const double GridStep = 40;   // matches the tile in LaserShow.xaml
    const double StreakLength = 180;
    const double UnitsPerSecond = 420;

    static readonly Color Cyan = Color.FromRgb(0x7F, 0xF6, 0xFF);
    static readonly Color Amber = Color.FromRgb(0xFF, 0xA0, 0x3A);

    readonly DispatcherTimer _spawn = new() { Interval = TimeSpan.FromSeconds(1.6) };
    readonly Random _random = new();

    public static readonly DependencyProperty IsRunningProperty = DependencyProperty.Register(
        nameof(IsRunning), typeof(bool), typeof(LightStreaks), new PropertyMetadata(false, (d, _) => ((LightStreaks)d).Update()));

    public bool IsRunning
    {
        get => (bool)GetValue(IsRunningProperty);
        set => SetValue(IsRunningProperty, value);
    }

    public LightStreaks()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _spawn.Tick += (_, _) =>
        {
            Launch();
            if (_random.Next(4) == 0) Launch();   // now and then two at once
        };
        Unloaded += (_, _) => _spawn.Stop();
        Loaded += (_, _) => Update();
    }

    void Update()
    {
        if (IsRunning && IsLoaded) _spawn.Start();
        else
        {
            _spawn.Stop();
            Children.Clear();
        }
    }

    void Launch()
    {
        if (ActualWidth < GridStep || ActualHeight < GridStep) return;
        bool across = _random.Next(2) == 0;              // along a horizontal line, or down a vertical one
        bool forward = _random.Next(2) == 0;
        var color = _random.Next(7) == 0 ? Amber : Cyan;

        // The grid starts at the window's corner; find where its lines fall in this element.
        var origin = TranslatePoint(new Point(0, 0), Window.GetWindow(this) ?? (UIElement)this);
        double span = across ? ActualHeight : ActualWidth;
        double offset = (across ? origin.Y : origin.X) % GridStep;
        int lines = (int)((span + offset) / GridStep);
        if (lines < 1) return;
        double line = _random.Next(1, lines + 1) * GridStep - offset;

        var streak = new Canvas();
        streak.Children.Add(Bar(across, forward, color, 9, 0.22));   // the glow
        streak.Children.Add(Bar(across, forward, color, 2, 1.0));    // the light
        double travel = (across ? ActualWidth : ActualHeight) + StreakLength * 2;
        double from = forward ? -StreakLength : travel - StreakLength, to = forward ? travel - StreakLength : -StreakLength;
        if (across) SetTop(streak, line); else SetLeft(streak, line);
        Children.Add(streak);

        var run = new DoubleAnimation(from, to, TimeSpan.FromSeconds(travel / UnitsPerSecond));
        run.Completed += (_, _) => Children.Remove(streak);
        streak.BeginAnimation(across ? LeftProperty : TopProperty, run);
    }

    /// <summary>A bar centered on its line, fading from nothing at its tail to the color, then white, at its head.</summary>
    static Rectangle Bar(bool across, bool forward, Color color, double thickness, double opacity)
    {
        var fade = new LinearGradientBrush
        {
            StartPoint = new Point(forward ? 0 : 1, 0.5),
            EndPoint = new Point(forward ? 1 : 0, 0.5),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0),
                new GradientStop(color, 0.85),
                new GradientStop(Colors.White, 1),
            },
        };
        if (!across) fade = new LinearGradientBrush(fade.GradientStops, new Point(0.5, forward ? 0 : 1), new Point(0.5, forward ? 1 : 0));
        var bar = new Rectangle { Fill = fade, Opacity = opacity, RadiusX = thickness / 2, RadiusY = thickness / 2 };
        if (across) { bar.Width = StreakLength; bar.Height = thickness; SetTop(bar, 0.5 - thickness / 2); }
        else { bar.Width = thickness; bar.Height = StreakLength; SetLeft(bar, 0.5 - thickness / 2); }
        return bar;
    }
}
