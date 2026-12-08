using Microsoft.Win32;
using Rewound.Core.Diagnostics;

namespace Rewound.App.Services;

/// <summary>
/// "Run Rewound in the tray when Windows starts" (SPEC §11): a value under HKCU\…\Run that starts this exe with
/// --tray. Only the current user's Run key; nothing needs administrator rights.
/// </summary>
public static class StartWithWindows
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "Rewound";
    public const string TrayArgument = "--tray";

    public static string Command => $"\"{Environment.ProcessPath}\" {TrayArgument}";

    /// <summary>The Run value is there and starts this copy of Rewound.</summary>
    public static bool IsSet
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string value && value.Equals(Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        }
    }

    /// <summary>
    /// Turned off in Task Manager's Startup apps (or Settings > Apps > Startup). Windows then skips the Run value,
    /// and only the person can turn it back on there.
    /// </summary>
    public static bool IsDisabledByWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                return key?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        }
    }

    /// <summary>Adds or removes the Run value. False if Windows wouldn't let it.</summary>
    public static bool Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(ValueName, Command);
            else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName);
            AppLog.Info(on ? $"Rewound starts with Windows: {Command}" : "Rewound no longer starts with Windows.");
            return true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Error("Couldn't change whether Rewound starts with Windows.", e);
            return false;
        }
    }
}
