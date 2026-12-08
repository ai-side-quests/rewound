using System.Diagnostics;
using Rewound.Core.Diagnostics;
using Rewound.Core.Storage;

namespace Rewound.App.Services;

/// <summary>
/// The profile on this PC: its data folder and its database. A store is opened for each piece of work and closed
/// after it, so nothing holds the database between snapshots.
/// </summary>
public sealed class Profile(SettingsStore settings, string? dataFolderOverride = null)
{
    public string DataFolder => dataFolderOverride ?? settings.Current.EffectiveDataFolder;

    public RewoundStore Open() => RewoundStore.Open(DataFolder);

    /// <summary>True once the data folder has a database (Rewound has been set up here).</summary>
    public bool Exists => File.Exists(Path.Combine(DataFolder, RewoundStore.FileName));
}

/// <summary>Runs work on its own STA thread: iTunes COM only answers on one.</summary>
public static class Sta
{
    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "Rewound STA work" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}

/// <summary>Opens folders, files and links with Windows.</summary>
public static class Shell
{
    public static void Open(string target)
    {
        try
        {
            // Folders and files Rewound points at, web pages, and pages of Windows Settings.
            if (Directory.Exists(target) || File.Exists(target) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error($"Couldn't open {target}.", e);
        }
    }

    /// <summary>Opens Explorer with the file selected.</summary>
    public static void Reveal(string file)
    {
        if (!File.Exists(file)) { Open(Path.GetDirectoryName(file) ?? file); return; }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { AppLog.Error($"Couldn't show {file}.", e); }
    }
}
