using System.Runtime.InteropServices;
using Rewound.Core.Diagnostics;
using Rewound.Core.Library;
using Rewound.Core.Storage;
using Rewound.Device;

namespace Rewound.Core.Snapshots;

/// <summary>What to read and how to save it.</summary>
public sealed record SnapshotOptions
{
    public bool PhoneOnly { get; init; }
    public bool ITunesOnly { get; init; }
    /// <summary>auto: live iTunes if it's open (falling back to its XML if it doesn't answer), else the XML. Or com, xml.</summary>
    public string ITunesFrom { get; init; } = "auto";
    public string Kind { get; init; } = SnapshotKinds.Manual;
    /// <summary>Stop if the linked phone isn't connected, instead of taking an iTunes-only snapshot.</summary>
    public bool RequirePhone { get; init; }
    /// <summary>How long to wait for the linked phone if it isn't there right now (it naps over Wi-Fi). None by default.</summary>
    public TimeSpan PhonePatience { get; init; }
    /// <summary>Read and match, but save nothing.</summary>
    public bool DryRun { get; init; }
}

/// <summary>Where a snapshot run tells what it's doing. The command line prints it; the app shows progress and rows.</summary>
public interface ISnapshotReporter
{
    /// <summary>A new step starts ("Reading the phone").</summary>
    void Step(string name);
    /// <summary>How far through the current step (iTunes reads songs one by one).</summary>
    void Progress(int done, int total) { }
    void Info(string message);
    void Warn(string message);
}

public sealed record SnapshotRun(
    SnapshotResult? Saved,
    SnapshotService.PairingPreview? Preview,
    LibraryRead? Phone,
    LibraryRead? ITunes,
    DeviceRow? Device);

/// <summary>A message for the person running the snapshot: nothing could be read, or the choices don't fit.</summary>
public sealed class SnapshotException(string message) : InvalidOperationException(message);

/// <summary>
/// One snapshot from start to end: find the linked phone and copy its music database (read only), read iTunes
/// (live, or its shared XML), then match and save. Run it on an STA thread: iTunes COM needs one.
/// </summary>
public sealed class SnapshotRunner(RewoundStore store)
{
    public SnapshotRun Run(SnapshotOptions o, ISnapshotReporter say, CancellationToken cancel = default)
    {
        if (o.PhoneOnly && o.ITunesOnly) throw new SnapshotException("Choose phone only or iTunes only, not both.");
        if (!SnapshotKinds.All.Contains(o.Kind) || o.Kind == SnapshotKinds.Migration) throw new SnapshotException($"Unknown snapshot kind \"{o.Kind}\".");
        if (o.ITunesFrom is not ("auto" or "com" or "xml")) throw new SnapshotException($"iTunes source must be auto, com or xml, not \"{o.ITunesFrom}\".");

        LibraryRead? phone = null;
        DeviceRow? device = null;
        if (!o.ITunesOnly)
        {
            say.Step("Reading the phone");
            var linked = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).ToList();
            var finder = new PhoneFinder();
            var match = finder.Find(linked.Select(l => l.Udid!).ToHashSet(), o.PhonePatience,
                () => say.Info($"Waiting for \"{linked[0].Name}\" to come back on Wi-Fi."), cancel);
            if (match is null)
            {
                string why = linked.Count == 0 ? "No phone is linked yet." : $"\"{linked[0].Name}\" isn't connected.";
                if (o.PhoneOnly || o.RequirePhone) throw new SnapshotException(why);
                say.Warn($"{why} Taking an iTunes-only snapshot.");
            }
            else
            {
                device = linked.First(l => l.Udid == match.Udid);
                string name = device.Name;
                say.Info($"Copying the music database from \"{name}\"{(PhoneFinder.IsWifi(match) ? " over Wi-Fi" : "")}.");
                string pullRoot = o.DryRun ? Directory.CreateTempSubdirectory("rewound-dry-").FullName : store.DataFolder;
                try
                {
                    var pulled = finder.Read(match, d => PhonePuller.Pull(d, pullRoot), e =>
                    {
                        AppLog.Info($"Reading the phone over Wi-Fi was cut off ({e.Message}); trying again.");
                        say.Info($"The Wi-Fi connection to \"{name}\" dropped. Trying again when it's back.");
                    }, cancel);
                    if (pulled.DeviceName != device.Name && !o.DryRun) store.UpdateDevice(device.Id, device.Udid, pulled.DeviceName);
                    phone = PhoneLibraryReader.Read(pulled.Folder, pulled.PulledAt);
                    say.Info($"Phone: {Songs(phone)} (iOS {pulled.IosVersion}).");
                }
                catch (Exception e) when (PhoneFinder.IsConnectionError(e))
                {
                    throw new SnapshotException($"Couldn't read \"{device.Name}\": {e.Message} Unlock it and try again.");
                }
                finally
                {
                    if (o.DryRun) TryDelete(pullRoot);
                }
            }
        }
        cancel.ThrowIfCancellationRequested();

        LibraryRead? itunes = null;
        if (!o.PhoneOnly)
        {
            say.Step("Reading iTunes");
            itunes = ReadITunes(o.ITunesFrom, say);
            if (itunes != null) say.Info($"iTunes: {Songs(itunes)}.");
            else if (o.ITunesOnly || phone is null) throw new SnapshotException("Couldn't read iTunes: it isn't open, and its shared library file wasn't found.");
            else say.Warn("iTunes isn't open and its shared library file wasn't found, so this is a phone-only snapshot.");
        }
        if (phone is null && itunes is null) throw new SnapshotException("There was nothing to read.");
        cancel.ThrowIfCancellationRequested();

        if (o.DryRun)
        {
            var preview = SnapshotService.Preview(phone?.Tracks ?? [], itunes?.Tracks ?? []);
            say.Info($"Dry run: {preview.Total:N0} songs; {preview.ById:N0} matched phone↔iTunes by ID, {preview.ByName:N0} by name; " +
                     $"{preview.PhoneOnly:N0} only on the phone, {preview.ITunesOnly:N0} only in iTunes. Nothing was saved.");
            return new SnapshotRun(null, preview, phone, itunes, device);
        }

        say.Step("Saving");
        var result = new SnapshotService(store).Take(new SnapshotRequest(phone, itunes, device, o.Kind));
        say.Info($"Snapshot #{result.Snapshot.Id} saved: {result.Tracks:N0} songs, {result.NewTracks:N0} new to Rewound.");
        if (phone != null && itunes != null)
            say.Info($"Matched phone↔iTunes: {result.PairedById:N0} by ID, {result.PairedByName:N0} by name; " +
                     $"{result.PhoneOnly:N0} only on the phone, {result.ITunesOnly:N0} only in iTunes.");
        foreach (var w in result.Warnings) say.Warn(w);
        if (phone != null) SayDropped(result.Snapshot, say);
        AppLog.Info($"Snapshot #{result.Snapshot.Id} ({result.Snapshot.Source}): {result.Tracks} songs, {result.NewTracks} new.");
        return new SnapshotRun(result, null, phone, itunes, device);
    }

    /// <summary>Says so when this is the snapshot that shows a sync took songs out of a playlist. It never fails the snapshot, which is saved.</summary>
    void SayDropped(SnapshotRow snapshot, ISnapshotReporter say)
    {
        try
        {
            var dropped = Playlists.DroppedSongs.Find(store).Where(d => d.GoneBy.Id == snapshot.Id).ToList();
            if (dropped.Count == 0) return;
            say.Warn($"The last sync took {(dropped.Count == 1 ? "a song" : $"{dropped.Count} songs")} you added on your iPhone out of " +
                     $"{Playlists.DroppedSongs.PlaylistNames(dropped)}. The Playlists page can put {(dropped.Count == 1 ? "it" : "them")} back.");
            AppLog.Info($"Snapshot #{snapshot.Id}: a sync dropped {dropped.Count} songs from playlists.");
        }
        catch (Exception e) { AppLog.Error("Couldn't look for songs a sync dropped.", e); }
    }

    static LibraryRead? ReadITunes(string from, ISnapshotReporter say)
    {
        if (from is "com" || (from is "auto" && ITunesComReader.IsITunesRunning()))
        {
            say.Info("Reading the library from iTunes.");
            try
            {
                return ITunesComReader.Read(say.Progress);
            }
            catch (COMException e) when (from is "auto")
            {
                // e.g. CO_E_SERVER_EXEC_FAILURE while iTunes is still starting (it can take minutes), NOTES §4.
                say.Warn($"iTunes didn't answer (error 0x{e.HResult:X8}); it may still be starting. Using its shared library file instead.");
                AppLog.Error("iTunes COM failed; falling back to the XML.", e);
            }
            catch (ITunesUnavailableException e) when (from is "auto")
            {
                say.Warn($"{e.Message} Using iTunes' shared library file for now.");
                AppLog.Error("iTunes can't be reached; falling back to the XML.", e);
            }
        }
        if (from is "xml" or "auto" && ITunesXmlReader.Find() is { } xml)
        {
            say.Info($"Reading iTunes' shared library file (saved {File.GetLastWriteTime(xml):MM/dd/yyyy h:mm tt}).");
            return ITunesXmlReader.Read(xml);
        }
        return null;
    }

    static string Songs(LibraryRead r) =>
        $"{r.Tracks.Count:N0} songs, {r.Tracks.Count(t => t.Plays > 0):N0} played, {r.Playlists.Count} playlist{(r.Playlists.Count == 1 ? "" : "s")}";

    static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
