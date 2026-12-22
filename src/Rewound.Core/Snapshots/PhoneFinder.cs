using System.Security.Authentication;
using Rewound.Device;

namespace Rewound.Core.Snapshots;

/// <summary>
/// Finds the linked phone and reads it with some patience. Over Wi-Fi an iPhone naps: Apple's service drops it from
/// its list and has it back a little later, again and again (NOTES §9). So a phone that was just there is waited for,
/// and a read a nap cut off is tried again. A cable needs neither.
/// </summary>
public sealed class PhoneFinder(Func<List<UsbmuxDevice>>? list = null, Action<TimeSpan, CancellationToken>? sleep = null)
{
    /// <summary>How long a phone seen over Wi-Fi may be missing before it counts as gone.</summary>
    public static readonly TimeSpan WifiPatience = TimeSpan.FromMinutes(2);
    static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);
    /// <summary>How often a read over Wi-Fi is tried in all.</summary>
    public const int Tries = 3;

    readonly Func<List<UsbmuxDevice>> _list = list ?? Usbmux.ListDevices;
    readonly Action<TimeSpan, CancellationToken> _sleep = sleep ?? ((time, cancel) => cancel.WaitHandle.WaitOne(time));

    public static bool IsWifi(UsbmuxDevice device) => device.ConnectionType != "USB";

    /// <summary>The connected phone among <paramref name="udids"/>; by cable if it's there both ways. Null if none is.</summary>
    public static UsbmuxDevice? Pick(IEnumerable<UsbmuxDevice> devices, IReadOnlySet<string> udids) =>
        devices.Where(d => udids.Contains(d.Udid)).OrderBy(d => IsWifi(d) ? 1 : 0).FirstOrDefault();

    /// <summary>Looks for the phone, for up to <paramref name="patience"/>. <paramref name="waiting"/> runs once if it isn't there yet.</summary>
    public UsbmuxDevice? Find(IReadOnlySet<string> udids, TimeSpan patience, Action? waiting = null, CancellationToken cancel = default)
    {
        if (udids.Count == 0) return null;
        for (var waited = TimeSpan.Zero; ; waited += LookEvery)
        {
            cancel.ThrowIfCancellationRequested();
            if (Pick(List(), udids) is { } found) return found;
            if (waited >= patience) return null;
            if (waited == TimeSpan.Zero) waiting?.Invoke();
            _sleep(LookEvery, cancel);
        }
    }

    /// <summary>
    /// Runs <paramref name="read"/> on the phone. If it fails over Wi-Fi, waits for the phone to be back and tries
    /// again, up to <see cref="Tries"/> times in all; <paramref name="retrying"/> gets the reason each time.
    /// </summary>
    public T Read<T>(UsbmuxDevice device, Func<UsbmuxDevice, T> read, Action<Exception>? retrying = null, CancellationToken cancel = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            try { return read(device); }
            catch (Exception e) when (IsConnectionError(e) && IsWifi(device) && attempt < Tries)
            {
                retrying?.Invoke(e);
                _sleep(LookEvery, cancel);
                if (Find(new HashSet<string> { device.Udid }, WifiPatience, null, cancel) is not { } back) throw;
                device = back;   // it comes back under a new device number, or by cable
            }
        }
    }

    /// <summary>The connection failed or was cut off (a cut-off TLS handshake is an AuthenticationException).</summary>
    public static bool IsConnectionError(Exception e) => e is IOException or AuthenticationException;

    List<UsbmuxDevice> List()
    {
        try { return _list(); }
        catch (IOException) { return []; }   // Apple Mobile Device Service not running: no phones
    }
}
