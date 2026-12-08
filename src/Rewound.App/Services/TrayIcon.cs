using System.Runtime.InteropServices;
using System.Windows.Interop;
using Rewound.Core.Diagnostics;

namespace Rewound.App.Services;

/// <summary>A command in the tray icon's menu.</summary>
public sealed record TrayMenuItem(string Text, Action Run, bool Enabled = true, bool IsDefault = false)
{
    /// <summary>A line between groups of commands.</summary>
    public static readonly TrayMenuItem Separator = new("-", () => { });
}

/// <summary>
/// Rewound's icon in the notification area (SPEC §2), straight on Shell_NotifyIcon so the app needs no WinForms:
/// a tooltip, a native menu (light or dark like the app), a click to open the window, and notifications, which
/// Windows shows as toasts. Lives on the UI thread, in a hidden window of its own.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const int CallbackMessage = 0x8000 + 1;             // WM_APP + 1
    const int WM_CONTEXTMENU = 0x007B, WM_NULL = 0x0000;
    const int NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401, NIN_BALLOONUSERCLICK = 0x0405;
    const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4, NOTIFYICON_VERSION_4 = 4;
    const int NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    const int NIIF_NONE = 0x00, NIIF_RESPECT_QUIET_TIME = 0x80;

    readonly HwndSource _window;
    readonly int _taskbarCreated;
    readonly IntPtr _icon;
    string _tip;
    bool _added;
    Action? _onNotificationClick;

    public TrayIcon(string tip)
    {
        _tip = tip;
        // An invisible tool window (never shown): it gets the icon's messages and owns its menu.
        _window = new HwndSource(new HwndSourceParameters("Rewound tray")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000),   // WS_POPUP
            ExtendedWindowStyle = 0x00000080,                                  // WS_EX_TOOLWINDOW
        });
        _window.AddHook(Hook);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _icon = LoadSmallIcon();
        Add();
    }

    /// <summary>A click (or Enter) on the icon.</summary>
    public event EventHandler? Clicked;

    /// <summary>The menu's commands, asked for each time it opens.</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? Menu { get; set; }

    /// <summary>Whether the menu should be dark, asked each time it opens.</summary>
    public Func<bool>? Dark { get; set; }

    /// <summary>The tooltip (Windows keeps up to 127 characters).</summary>
    public string Tip
    {
        get => _tip;
        set
        {
            _tip = value.Length > 127 ? value[..127] : value;
            var data = Data(NIF_TIP | NIF_SHOWTIP);
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    /// <summary>Shows a notification from the icon; <paramref name="onClick"/> runs if it's clicked.</summary>
    public void Notify(string title, string text, Action? onClick = null)
    {
        _onNotificationClick = onClick;
        var data = Data(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_NONE | NIIF_RESPECT_QUIET_TIME;
        if (!Shell_NotifyIcon(NIM_MODIFY, ref data)) AppLog.Info($"Windows didn't show the notification \"{title}\".");
    }

    void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!_added) { AppLog.Info("Couldn't add the tray icon (the taskbar may not be running yet)."); return; }
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    NOTIFYICONDATA Data(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreated)
        {
            // Explorer restarted: the icon has to be added again.
            Add();
            return IntPtr.Zero;
        }
        if (msg != CallbackMessage) return IntPtr.Zero;

        handled = true;
        switch ((int)(lParam.ToInt64() & 0xFFFF))
        {
            case NIN_SELECT or NIN_KEYSELECT:
                Clicked?.Invoke(this, EventArgs.Empty);
                break;
            case WM_CONTEXTMENU:
                long w = wParam.ToInt64();
                ShowMenu((short)(w & 0xFFFF), (short)((w >> 16) & 0xFFFF));
                break;
            case NIN_BALLOONUSERCLICK:
                var click = _onNotificationClick;
                _onNotificationClick = null;
                click?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    void ShowMenu(int x, int y)
    {
        var items = Menu?.Invoke() ?? [];
        if (items.Count == 0) return;
        DarkMenus(Dark?.Invoke() ?? false);

        IntPtr menu = CreatePopupMenu();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (ReferenceEquals(item, TrayMenuItem.Separator)) { AppendMenu(menu, 0x0800, IntPtr.Zero, null); continue; }   // MF_SEPARATOR
                AppendMenu(menu, item.Enabled ? 0 : 0x0001, i + 1, item.Text);                                                   // MF_GRAYED
                if (item.IsDefault) SetMenuDefaultItem(menu, i + 1, false);
            }
            // The menu closes on a click elsewhere only if its window is in front (a documented quirk).
            SetForegroundWindow(_window.Handle);
            int chosen = TrackPopupMenuEx(menu, 0x0100 | 0x0002 | 0x0080, x, y, _window.Handle, IntPtr.Zero);   // RETURNCMD | RIGHTBUTTON | NONOTIFY
            PostMessage(_window.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= items.Count && items[chosen - 1].Enabled) items[chosen - 1].Run();
        }
        finally { DestroyMenu(menu); }
    }

    /// <summary>
    /// Native menus are light unless the process asks otherwise. uxtheme's SetPreferredAppMode (ordinal 135,
    /// Windows 10 1903 and later) is how Windows' own apps ask; on Windows without it the menu just stays light.
    /// </summary>
    static void DarkMenus(bool dark)
    {
        try
        {
            SetPreferredAppMode(dark ? 2 : 3);   // ForceDark : ForceLight
            FlushMenuThemes();
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }
    }

    /// <summary>Rewound's icon at the notification area's size (it grows with the display scale).</summary>
    static IntPtr LoadSmallIcon()
    {
        IntPtr[] small = [IntPtr.Zero];
        if (Environment.ProcessPath is { } exe && ExtractIconEx(exe, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero) return small[0];
        return LoadIcon(IntPtr.Zero, 32512);   // IDI_APPLICATION
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        _window.RemoveHook(Hook);
        _window.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[] small, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern IntPtr LoadIcon(IntPtr instance, int name);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, int flags, nint id, string? text);
    [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, int item, bool byPosition);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, int flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();
}
