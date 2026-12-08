using System.Security.Cryptography;
using System.Text;

namespace Rewound.App.Services;

/// <summary>
/// One Rewound per settings file: starting it again (from the Start menu, say, while it's in the tray) brings the
/// running one's window up instead of opening a second copy.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    readonly Mutex _mutex;
    readonly EventWaitHandle _show;
    readonly RegisteredWaitHandle? _wait;

    SingleInstance(Mutex mutex, EventWaitHandle show, Action onShow)
    {
        _mutex = mutex;
        _show = show;
        _wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// Claims this settings file. Null when another Rewound already has it: that one is asked to show its window
    /// (unless <paramref name="signal"/> is false) and this one should quit. <paramref name="onShow"/> runs on a
    /// pool thread when a later start asks this one to show.
    /// </summary>
    public static SingleInstance? Claim(string settingsFile, bool signal, Action onShow)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(settingsFile).ToUpperInvariant())))[..16];
        var mutex = new Mutex(initiallyOwned: true, $@"Local\Rewound-{id}", out bool created);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\Rewound-{id}-show");
        if (created) return new SingleInstance(mutex, show, onShow);

        if (signal)
        {
            AllowSetForegroundWindow(-1);   // ASFW_ANY: let the running one bring its window to the front
            show.Set();
        }
        show.Dispose();
        mutex.Dispose();
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _show.Dispose();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }   // not owned on this thread
        _mutex.Dispose();
    }
}
