using CommunityToolkit.Mvvm.ComponentModel;

namespace Rewound.App.ViewModels;

/// <summary>A page in the window. <see cref="Shown"/> runs each time it's navigated to.</summary>
public abstract class PageViewModel : ObservableObject
{
    public abstract string Title { get; }

    public virtual void Shown() { }
}

/// <summary>A choice among several (a radio button): its label, and whether it's the one chosen.</summary>
public sealed partial class Choice<T>(T value, string label, Action<T> chosen) : ObservableObject
{
    bool _syncing;

    public T Value { get; } = value;
    public string Label { get; } = label;
    public string? Hint { get; init; }
    /// <summary>A theme's palette, for theme choices.</summary>
    public IReadOnlyList<string> Swatches { get; init; } = [];
    public bool HasSwatches => Swatches.Count > 0;
    public bool IsAnimated { get; init; }
    public string? Glyph { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && !_syncing) chosen(Value);
    }

    /// <summary>Checks or unchecks this to match <paramref name="current"/>, without calling back.</summary>
    public void Sync(T current)
    {
        _syncing = true;
        IsSelected = EqualityComparer<T>.Default.Equals(current, Value);
        _syncing = false;
    }
}

public static class ChoiceExtensions
{
    public static void Sync<T>(this IEnumerable<Choice<T>> choices, T current)
    {
        foreach (var c in choices) c.Sync(current);
    }
}
