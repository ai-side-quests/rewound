using System.Reflection;
using System.Runtime.InteropServices;
using Rewound.Core.Library;
using Rewound.Core.Text;

namespace Rewound.Core.Sync;

public enum PlayPushOutcome
{
    /// <summary>Applied: the count was raised.</summary>
    Raised,
    /// <summary>Dry run: the count would be raised.</summary>
    WouldRaise,
    /// <summary>iTunes already has at least the phone's count (played on this PC, or pushed before).</summary>
    UpToDate,
    /// <summary>iTunes has no song with that ID any more.</summary>
    NotFound,
    /// <summary>iTunes refuses to change it (usually a purchase that isn't downloaded, NOTES §4).</summary>
    Locked,
    Failed,
}

public sealed record PlayPushResult(PlayPushItem Item, PlayPushOutcome Outcome, int Before, int After, bool DateChanged, string? Detail)
{
    public bool Ok => Outcome is PlayPushOutcome.Raised or PlayPushOutcome.WouldRaise or PlayPushOutcome.UpToDate;
}

/// <summary>
/// Raises iTunes play counts over COM (SPEC §9). Only ever raises a count, and sets the last-played date only when the
/// phone's is later, so running it again changes nothing. A dry run finds each song and reads its values the same way,
/// then stops short of setting anything.
/// </summary>
public static class ITunesPlayWriter
{
    /// <summary>ITUNES_E_OBJECTLOCKED, "The track is not modifiable".</summary>
    public const int ObjectLocked = unchecked((int)0xA0040203);
    const int TrackKindFile = 1;

    public static IReadOnlyList<PlayPushResult> Push(IReadOnlyList<PlayPushItem> items, bool apply,
                                                     Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        if (!ITunesComReader.IsITunesRunning()) throw new InvalidOperationException("Open iTunes first, then try again.");
        var type = Type.GetTypeFromProgID("iTunes.Application")
            ?? throw new InvalidOperationException("iTunes for Windows isn't installed (no iTunes.Application).");
        object app = Activator.CreateInstance(type)!;
        object tracks = Get(Get(app, "LibraryPlaylist")!, "Tracks")!;

        var results = new List<PlayPushResult>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(i, items.Count);
            results.Add(PushOne(tracks, items[i], apply));
        }
        progress?.Invoke(items.Count, items.Count);
        return results;
    }

    static PlayPushResult PushOne(object tracks, PlayPushItem item, bool apply)
    {
        var (high, low) = Split(item.ITunesPid);
        object? t = null;
        try
        {
            try { t = Get(tracks, "ItemByPersistentID", high, low); }
            catch (Exception e) when (e is TargetInvocationException or COMException) { t = null; }
            if (t is null) return new(item, PlayPushOutcome.NotFound, 0, 0, false, "iTunes doesn't have this song any more.");

            int before = Convert.ToInt32(Get(t, "PlayedCount"));
            if (before >= item.PhonePlays) return new(item, PlayPushOutcome.UpToDate, before, before, false, null);

            var current = Get(t, "PlayedDate") is DateTime d ? AppleTime.FromCom(d) : null;
            bool newerDate = item.LastPlayed is { } lp && (current is null || lp > current.Value.AddMinutes(1));

            // Writes to a song with no file on this PC are refused (cloud-only purchases): say so before trying.
            bool hasFile = Convert.ToInt32(Get(t, "Kind")) == TrackKindFile && (Convert.ToString(TryGet(t, "Location")) ?? "").Length > 0;
            if (!hasFile)
                return new(item, PlayPushOutcome.Locked, before, before, false,
                    "iTunes has no file for it (a purchase that isn't downloaded?). Download it in iTunes, then push again.");

            if (!apply) return new(item, PlayPushOutcome.WouldRaise, before, item.PhonePlays, newerDate, null);

            Set(t, "PlayedCount", item.PhonePlays);
            if (newerDate) Set(t, "PlayedDate", item.LastPlayed!.Value.LocalDateTime);
            int after = Convert.ToInt32(Get(t, "PlayedCount"));
            return after == item.PhonePlays
                ? new(item, PlayPushOutcome.Raised, before, after, newerDate, null)
                : new(item, PlayPushOutcome.Failed, before, after, false, $"iTunes kept {after:N0} instead of {item.PhonePlays:N0}.");
        }
        catch (Exception e) when (Unwrap(e) is COMException c)
        {
            return c.HResult == ObjectLocked
                ? new(item, PlayPushOutcome.Locked, 0, 0, false, "iTunes won't change this song (often a purchase that isn't downloaded). Download it in iTunes, then push again.")
                : new(item, PlayPushOutcome.Failed, 0, 0, false, $"iTunes said no (error 0x{c.HResult:X8}): {c.Message}");
        }
        finally
        {
            if (t != null) Marshal.ReleaseComObject(t);
        }
    }

    /// <summary>A persistent ID's two halves, as iTunes' COM methods take them.</summary>
    public static (int High, int Low) Split(string pid)
    {
        ulong v = Convert.ToUInt64(pid, 16);
        return (unchecked((int)(uint)(v >> 32)), unchecked((int)(uint)v));
    }

    static Exception Unwrap(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? inner : e;

    static object? Get(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args);

    static void Set(object target, string name, object value) =>
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, [value]);

    static object? TryGet(object target, string name)
    {
        try { return Get(target, name); }
        catch (Exception e) when (e is TargetInvocationException or MissingMethodException or COMException) { return null; }
    }
}
