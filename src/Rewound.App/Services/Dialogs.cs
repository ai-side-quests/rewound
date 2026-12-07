using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Rewound.App.Services;

/// <summary>
/// Questions and messages shown inside the window, in the theme, over a dimmed page (never a Windows message box).
/// One at a time; the window's overlay binds to this.
/// </summary>
public sealed partial class Dialogs : ObservableObject
{
    TaskCompletionSource<bool>? _answer;

    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial string ConfirmText { get; set; } = "OK";
    [ObservableProperty] public partial string CancelText { get; set; } = "Cancel";
    [ObservableProperty] public partial bool ShowCancel { get; set; }
    /// <summary>The action can't be undone: the button is red.</summary>
    [ObservableProperty] public partial bool IsDanger { get; set; }

    /// <summary>Tells something; finishes when OK is pressed.</summary>
    public Task Tell(string title, string message) => Open(title, message, "OK", null, false);

    /// <summary>Asks; true when the action button is pressed.</summary>
    public Task<bool> Ask(string title, string message, string confirm, string cancel = "Cancel", bool danger = false) =>
        Open(title, message, confirm, cancel, danger);

    Task<bool> Open(string title, string message, string confirm, string? cancel, bool danger)
    {
        _answer?.TrySetResult(false);
        _answer = new TaskCompletionSource<bool>();
        Title = title;
        Message = message;
        ConfirmText = confirm;
        CancelText = cancel ?? "";
        ShowCancel = cancel != null;
        IsDanger = danger;
        IsOpen = true;
        return _answer.Task;
    }

    [RelayCommand] void Confirm() => Close(true);
    [RelayCommand] void Cancel() => Close(false);

    void Close(bool result)
    {
        IsOpen = false;
        _answer?.TrySetResult(result);
        _answer = null;
    }
}
