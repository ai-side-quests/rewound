using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Rewound.App.Services;

/// <summary>
/// Why Apple's iPhone connection (usbmux) might not be there. iTunes from the Microsoft Store has no Windows
/// service: its connection runs from a startup app, "iTunes Mobile Device Helper", which ships turned off, so after a
/// restart the phone can't be reached until iTunes is opened. Only the person can turn a startup app on (Settings >
/// Apps > Startup); Rewound reads its state to say so. Only looks; changes nothing.
/// </summary>
public static class AppleConnection
{
    public const string HelperName = "iTunes Mobile Device Helper";
    public const string StartupApps = "ms-settings:startupapps";

    /// <summary>
    /// Whether the Store iTunes' mobile device startup app is on. Null when there's no such app to ask about (desktop
    /// iTunes, which uses a Windows service, or no iTunes).
    /// </summary>
    public static bool? HelperEnabled()
    {
        const string Apps = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
        try
        {
            using var apps = Registry.CurrentUser.OpenSubKey(Apps);
            string? family = apps?.GetSubKeyNames().FirstOrDefault(n => n.StartsWith("AppleInc.iTunes_", StringComparison.OrdinalIgnoreCase));
            if (family is null) return null;
            using var task = apps!.OpenSubKey($@"{family}\AppleMobileDeviceProcess");
            if (task is null) return false;   // never turned on: Windows keeps no state until then
            // StartupTaskState: 0 Disabled, 1 DisabledByUser, 2 Enabled, 3 DisabledByPolicy, 4 EnabledByPolicy.
            return task.GetValue("State") is int state && state is 2 or 4;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    /// <summary>
    /// An iPhone (or iPad) is plugged in by USB, as far as Windows can tell (Apple's vendor ID with an iOS device's
    /// product ID). Works without Apple's connection, so Rewound can tell "not plugged in" from "can't reach it".
    /// </summary>
    public static bool IPhonePluggedIn()
    {
        const int FilterEnumerator = 0x1, FilterPresent = 0x100;
        try
        {
            if (CM_Get_Device_ID_List_Size(out int size, "USB", FilterEnumerator | FilterPresent) != 0 || size <= 1) return false;
            var buffer = new char[size];
            if (CM_Get_Device_ID_List("USB", buffer, size, FilterEnumerator | FilterPresent) != 0) return false;
            return new string(buffer).Split('\0').Any(id => id.StartsWith(@"USB\VID_05AC&PID_12", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>What to do when the connection isn't running, for this PC's iTunes.</summary>
    public static string Advice(bool? helperEnabled) => helperEnabled == false
        ? $"Apple's iPhone connection isn't running. Open iTunes once, or turn on \"{HelperName}\" in Settings > Apps > Startup so it runs whenever you sign in."
        : "Apple's iPhone connection isn't running. Open iTunes once, or restart the PC.";

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
    static extern int CM_Get_Device_ID_List_Size(out int length, string filter, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")]
    static extern int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, int length, int flags);
}
