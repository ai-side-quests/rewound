using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Snapshots;

namespace Rewound.App.ViewModels;

/// <summary>One line in a job's Results table.</summary>
public sealed record JobRow(DateTime At, string Action, string Details, string Result, string Tone)
{
    public string TimeText => At.ToString("h:mm:ss tt");
}

/// <summary>
/// A page that runs a job (docs/UI.md, Jobs): Run and Cancel, then a progress card, a result banner and a
/// Results table. A job asks first in <see cref="Prepare"/>, then does its work in <see cref="Execute"/>,
/// reporting through <see cref="Step"/>, <see cref="StepProgress"/> and <see cref="Log"/> from any thread.
/// </summary>
public abstract partial class JobViewModel : PageViewModel
{
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch _watch = new();
    CancellationTokenSource? _cancel;
    int _steps = 1, _step = -1;

    protected JobViewModel(Dialogs dialogs)
    {
        Dialogs = dialogs;
        _clock.Tick += (_, _) => ElapsedText = Elapsed(_watch.Elapsed);
    }

    protected Dialogs Dialogs { get; }

    /// <summary>The Run button's text.</summary>
    public abstract string RunText { get; }
    /// <summary>What the status bar says while this runs.</summary>
    public abstract string BusyText { get; }

    public ObservableCollection<JobRow> Rows { get; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(CancelCommand))]
    public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool HasRun { get; set; }
    /// <summary>The last run finished and did its work (it wasn't stopped and didn't fail).</summary>
    public bool Succeeded { get; private set; }
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial string ProgressLabel { get; set; } = "";
    [ObservableProperty] public partial string ProgressDetail { get; set; } = "";
    [ObservableProperty] public partial string ElapsedText { get; set; } = "";
    [ObservableProperty] public partial string BannerText { get; set; } = "";
    [ObservableProperty] public partial string BannerTone { get; set; } = "good";
    [ObservableProperty] public partial string SummaryText { get; set; } = "";

    public bool HasBanner => BannerText.Length > 0;
    public string PercentText => $"{Percent:0}%";
    partial void OnBannerTextChanged(string value) => OnPropertyChanged(nameof(HasBanner));
    partial void OnPercentChanged(double value) => OnPropertyChanged(nameof(PercentText));

    public event EventHandler? Finished;

    /// <summary>Asks any questions first. False: don't start.</summary>
    protected virtual Task<bool> Prepare() => Task.FromResult(true);

    /// <summary>The work. Returns the success banner's text.</summary>
    protected abstract Task<string> Execute(CancellationToken cancel);

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task Run()
    {
        if (!await Prepare()) return;
        _cancel = new CancellationTokenSource();
        Rows.Clear();
        BannerText = SummaryText = ProgressDetail = "";
        Percent = 0;
        _step = -1;
        HasRun = IsRunning = true;
        Succeeded = false;
        _watch.Restart();
        ElapsedText = Elapsed(TimeSpan.Zero);
        _clock.Start();
        try
        {
            string done = await Execute(_cancel.Token);
            Percent = 100;
            ProgressLabel = "Done";
            BannerTone = "good";
            BannerText = done;
            Succeeded = true;
        }
        catch (OperationCanceledException)
        {
            ProgressLabel = "Stopped";
            BannerTone = "warn";
            BannerText = "Stopped. Nothing was saved.";
        }
        catch (Exception e)
        {
            AppLog.Error($"{Title} failed.", e);
            ProgressLabel = "Didn't finish";
            BannerTone = "bad";
            BannerText = e is InvalidOperationException or IOException or UnauthorizedAccessException ? e.Message : $"Something went wrong: {e.Message}";
            Log("Stopped", e.Message, "Failed", "bad");
        }
        finally
        {
            _watch.Stop();
            _clock.Stop();
            ElapsedText = Elapsed(_watch.Elapsed);
            IsRunning = false;
            _cancel.Dispose();
            _cancel = null;
            Finished?.Invoke(this, EventArgs.Empty);
        }
    }

    bool CanRun() => !IsRunning;

    [RelayCommand(CanExecute = nameof(IsRunning))]
    void Cancel() => _cancel?.Cancel();

    /// <summary>Asks the running job to stop and waits up to five seconds for it.</summary>
    public async Task StopAndWait()
    {
        _cancel?.Cancel();
        for (int i = 0; i < 50 && IsRunning; i++) await Task.Delay(100);
    }

    // ---- reporting, from any thread

    protected void SetSteps(int count) => OnUi(() => _steps = Math.Max(1, count));

    protected void Step(string name) => OnUi(() =>
    {
        _step = Math.Min(_step + 1, _steps - 1);
        ProgressLabel = name;
        ProgressDetail = "";
        Percent = 100.0 * _step / _steps;
    });

    protected void StepProgress(int done, int total) => OnUi(() =>
    {
        if (total <= 0) return;
        Percent = 100.0 * (Math.Max(0, _step) + Math.Clamp((double)done / total, 0, 1)) / _steps;
        ProgressDetail = $"{done:N0} of {total:N0}";
    });

    protected void Detail(string text) => OnUi(() => ProgressDetail = text);

    protected void Log(string action, string details, string result = "Done", string tone = "good") =>
        OnUi(() => Rows.Add(new JobRow(DateTime.Now, action, details, result, tone)));

    /// <summary>Turns a runner's messages into progress and Results rows.</summary>
    protected ISnapshotReporter Reporter() => new JobReporter(this);

    sealed class JobReporter(JobViewModel page) : ISnapshotReporter
    {
        string _step = "";
        public void Step(string name) { _step = name; page.Step(name); }
        public void Progress(int done, int total) => page.StepProgress(done, total);
        public void Info(string message) => page.Log(_step, message);
        public void Warn(string message) => page.Log(_step, message, "Note", "warn");
    }

    static void OnUi(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a();
        else d.BeginInvoke(a);
    }

    static string Elapsed(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}
