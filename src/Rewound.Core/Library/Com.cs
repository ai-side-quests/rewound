using System.Reflection;
using System.Runtime.InteropServices;
using Rewound.Core.Text;

namespace Rewound.Core.Library;

/// <summary>Rewound can't get to iTunes at all; the message says what to do.</summary>
public sealed class ITunesUnavailableException(string message) : InvalidOperationException(message);

/// <summary>Late-bound calls into iTunes' COM objects.</summary>
internal static class Com
{
    public static object? Get(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args);

    public static object Need(object target, string name, params object[] args) =>
        Get(target, name, args) ?? throw new InvalidOperationException($"iTunes returned nothing for {name}.");

    public static void Set(object target, string name, object value) =>
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, [value]);

    public static object? Call(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args);

    /// <summary>For properties only some objects have: null instead of an exception.</summary>
    public static object? TryGet(object target, string name)
    {
        try { return Get(target, name); }
        catch (Exception e) when (e is TargetInvocationException or MissingMethodException or COMException) { return null; }
    }

    public static string PersistentId(object app, object obj)
    {
        int high = Convert.ToInt32(Need(app, "ITObjectPersistentIDHigh", obj));
        int low = Convert.ToInt32(Need(app, "ITObjectPersistentIDLow", obj));
        return AppleTime.Hex(((long)high << 32) | (uint)low);
    }

    /// <summary>A persistent ID's two halves, as iTunes' ItemByPersistentID takes them.</summary>
    public static (int High, int Low) Split(string pid)
    {
        ulong v = Convert.ToUInt64(pid, 16);
        return (unchecked((int)(uint)(v >> 32)), unchecked((int)(uint)v));
    }

    public static Exception Unwrap(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? inner : e;

    public static void Release(object? o)
    {
        if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
    }

    /// <summary>Starts talking to the running iTunes. Refuses to start it: a write needs iTunes open and ready.</summary>
    public static object ITunes()
    {
        if (!ITunesComReader.IsITunesRunning()) throw new InvalidOperationException("Open iTunes first, then try again.");
        return Activator.CreateInstance(ITunesType())!;
    }

    /// <summary>iTunes' COM class. The Microsoft Store's iTunes doesn't show it to programs running as administrator (NOTES §4).</summary>
    public static Type ITunesType() =>
        Type.GetTypeFromProgID("iTunes.Application") ?? throw new ITunesUnavailableException(NoITunesText(Environment.IsPrivilegedProcess));

    internal static string NoITunesText(bool asAdministrator) => asAdministrator
        ? "Rewound is running as administrator, and iTunes from the Microsoft Store can't be reached that way. " +
          "Quit Rewound and open it from the Start menu."
        : "Windows can't find iTunes. If it's installed, open it once and try again.";
}
