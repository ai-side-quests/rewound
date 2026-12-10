using System.Runtime.InteropServices;
using Rewound.Core.Diagnostics;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;

namespace Rewound.Core.Health;

/// <summary>
/// One health scan from start to end: read iTunes (its shared XML first, since only it tells a cloud-only purchase from
/// a missing file; live iTunes if there's no XML), read the phone's latest saved pull (the phone itself isn't needed),
/// scan, and save health.json. Nothing in iTunes, on the phone or in the music files is changed.
/// </summary>
public static class HealthRunner
{
    public static HealthReport Run(string dataFolder, ISnapshotReporter say, CancellationToken cancel = default)
    {
        say.Step("Reading iTunes");
        LibraryRead? itunes = null;
        string? source = null;
        if (ITunesXmlReader.Find() is { } xml)
        {
            source = $"iTunes' shared library file (saved {File.GetLastWriteTime(xml):MM/dd/yyyy h:mm tt})";
            say.Info($"Reading {source}.");
            itunes = ITunesXmlReader.Read(xml);
        }
        else if (ITunesComReader.IsITunesRunning())
        {
            source = "iTunes";
            say.Info("Reading the library from iTunes.");
            try { itunes = ITunesComReader.Read(say.Progress); }
            catch (COMException e)
            {
                say.Warn($"iTunes didn't answer (error 0x{e.HResult:X8}); it may still be starting.");
                AppLog.Error("iTunes COM failed during the health scan.", e);
                source = null;
            }
        }
        if (itunes is null) say.Warn("iTunes isn't open and its shared library file wasn't found, so only the phone is checked.");
        else say.Info($"iTunes: {itunes.Tracks.Count:N0} songs.");
        cancel.ThrowIfCancellationRequested();

        say.Step("Reading the phone's last copy");
        LibraryRead? phone = null;
        if (PhonePuller.Latest(dataFolder) is { } pull)
        {
            phone = PhoneLibraryReader.Read(pull.Folder, pull.PulledAt);
            say.Info($"Phone: {phone.Tracks.Count:N0} songs, as of {pull.PulledAt:MM/dd/yyyy h:mm tt}.");
        }
        else say.Warn("There's no copy of the phone's library yet; take a snapshot with the phone connected to check it too.");
        if (itunes is null && phone is null) throw new InvalidOperationException("There was nothing to check: iTunes couldn't be read and there's no copy of the phone's library.");
        cancel.ThrowIfCancellationRequested();

        say.Step("Checking songs and files");
        var report = HealthScanner.Scan(itunes, phone, source, say.Progress, cancel);
        report.Save(dataFolder);
        AppLog.Info($"Health scan: {report.Issues.Count} issues ({string.Join(", ", Enum.GetValues<HealthIssueKind>().Select(k => $"{k} {report.Count(k)}"))}), {report.Mp3sChecked} MP3s checked.");
        return report;
    }
}
