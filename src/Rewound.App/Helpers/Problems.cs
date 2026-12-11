namespace Rewound.App.Helpers;

/// <summary>Turns an unexpected error into words for the user.</summary>
public static class Problems
{
    /// <summary>
    /// A file of .NET itself is gone. That happens when .NET is updated while Rewound runs: the update removes the
    /// old version, and the first time Rewound needs a part it hasn't loaded yet, it isn't there. Only a restart helps.
    /// </summary>
    public static bool IsDotNetUpdated(Exception e)
    {
        for (var x = e; x != null; x = x.InnerException)
            if (x is FileNotFoundException or FileLoadException && FileName(x) is { } name
                && (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal)
                    || name.StartsWith("netstandard", StringComparison.Ordinal) || name.StartsWith("mscorlib", StringComparison.Ordinal)))
                return true;
        return false;
    }

    public const string RestartText = ".NET was updated while Rewound was running. Quit Rewound (right-click its icon in the notification area) and start it again.";

    /// <summary>What to tell the user: never blank.</summary>
    public static string Describe(Exception e)
    {
        if (IsDotNetUpdated(e)) return RestartText;
        string message = e.Message.Trim();
        return message.Length > 0 ? message : e.GetType().Name;
    }

    static string? FileName(Exception e) => e switch
    {
        FileNotFoundException f => f.FileName,
        FileLoadException f => f.FileName,
        _ => null,
    };
}
