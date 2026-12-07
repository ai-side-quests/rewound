using System.Globalization;
using System.Text.Json;
using Rewound.Core.Library;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Text;

namespace Rewound.Core.Migration;

/// <summary>One prototype snapshot to bring in: its raw phone pull when there is one (full detail), else its JSON.</summary>
public sealed record MigrationItem(DateTimeOffset TakenAt, string? PullFolder, string? SnapshotJson, bool AlreadyImported)
{
    public string Description => PullFolder != null ? $"phone database pulled {TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt}"
                                                    : $"snapshot file from {TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt}";
}

public sealed record MigrationPlan(string From, IReadOnlyList<MigrationItem> Items, IReadOnlyList<string> Reports);

/// <summary>
/// Imports the MyRewound prototype's data (SPEC §12): <c>snapshots\*.json</c> (C# snapshot format, see
/// reference/myrewound-csharp/Models.cs), <c>phone\pulls\*</c> (raw phone databases) and <c>reports\*.json</c>.
/// The prototype's folder is only read, never changed.
/// </summary>
public sealed class PrototypeImporter(RewoundStore store)
{
    public const string ImportedDeviceName = "iPhone (imported from MyRewound)";

    /// <summary>The prototype's folder under Documents.</summary>
    public const string FolderName = "MyRewound";

    /// <summary>The prototype's earlier name. Its folder may still be called this; it's only read, so it isn't renamed.</summary>
    public const string LegacyFolderName = "MyWrapped";

    public static string DefaultFolder => FindFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    /// <summary>Documents\MyRewound, or the older Documents\MyWrapped when only that one exists.</summary>
    public static string FindFolder(string documents)
    {
        string current = Path.Combine(documents, FolderName), legacy = Path.Combine(documents, LegacyFolderName);
        return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
    }

    public MigrationPlan Plan(string from)
    {
        if (!Directory.Exists(from)) throw new DirectoryNotFoundException($"There's no prototype data folder at {from}.");

        // Snapshot files are named snapshot-yyyy-MM-dd.json; pulls are folders named yyyy-MM-dd.
        var jsonByDate = Files(Path.Combine(from, "snapshots"), "snapshot-*.json")
            .Select(f => (date: ParseDate(Path.GetFileNameWithoutExtension(f)["snapshot-".Length..]), file: f))
            .Where(x => x.date != null).ToDictionary(x => x.date!.Value, x => x.file);
        var pullByDate = Dirs(Path.Combine(from, "phone", "pulls"))
            .Where(d => File.Exists(Path.Combine(d, "MediaLibrary.sqlitedb")))
            .Select(d => (date: ParseDate(Path.GetFileName(d)), dir: d))
            .Where(x => x.date != null).ToDictionary(x => x.date!.Value, x => x.dir);

        var existing = store.Snapshots().Where(s => s.Kind == SnapshotKinds.Migration).Select(s => s.TakenAt.ToUnixTimeSeconds()).ToHashSet();
        var items = new List<MigrationItem>();
        foreach (var date in jsonByDate.Keys.Union(pullByDate.Keys).Order())
        {
            var json = jsonByDate.GetValueOrDefault(date);
            var pull = pullByDate.GetValueOrDefault(date);
            // The snapshot file records when it was taken; a pull alone is dated by its folder.
            var takenAt = (json != null ? ReadTakenAt(json) : null) ?? new DateTimeOffset(Directory.GetLastWriteTime(pull!));
            items.Add(new MigrationItem(takenAt, pull, json, existing.Contains(takenAt.ToUnixTimeSeconds())));
        }
        return new MigrationPlan(from, items, Files(Path.Combine(from, "reports"), "*.*").ToList());
    }

    public List<SnapshotResult> Import(MigrationPlan plan, Action<string>? log = null)
    {
        var results = new List<SnapshotResult>();
        var device = store.Devices().FirstOrDefault(d => d.Udid is null && d.Name == ImportedDeviceName);
        var snapshots = new SnapshotService(store);

        foreach (var item in plan.Items.Where(i => !i.AlreadyImported))
        {
            device ??= store.AddDevice(null, ImportedDeviceName, item.TakenAt);
            SnapshotResult result;
            if (item.PullFolder != null)
            {
                var read = PhoneLibraryReader.Read(item.PullFolder, item.TakenAt);
                result = snapshots.Take(new SnapshotRequest(read, null, device, SnapshotKinds.Migration,
                    Note: "Imported from MyRewound (phone database)", TakenAt: item.TakenAt));
                CopyPull(item.PullFolder, item.TakenAt);
            }
            else
            {
                var read = ReadSnapshotJson(item.SnapshotJson!, out bool fromPhone);
                result = snapshots.Take(new SnapshotRequest(fromPhone ? read : null, fromPhone ? null : read, fromPhone ? device : null,
                    SnapshotKinds.Migration, Note: "Imported from MyRewound (snapshot file)", SourceOverride: SnapshotSources.Import,
                    TakenAt: item.TakenAt));
            }
            log?.Invoke($"Imported {item.Description}: {result.Tracks:N0} songs.");
            results.Add(result);
        }

        // Keep copies of the prototype's reports for reference (they aren't used for comparisons).
        if (plan.Reports.Count > 0)
        {
            var dest = Directory.CreateDirectory(Path.Combine(store.DataFolder, "imported", "MyRewound", "reports"));
            foreach (var f in plan.Reports) File.Copy(f, Path.Combine(dest.FullName, Path.GetFileName(f)), overwrite: true);
        }
        store.SetSetting("migrated_from", plan.From);
        return results;
    }

    void CopyPull(string pullFolder, DateTimeOffset takenAt)
    {
        var dest = Directory.CreateDirectory(Path.Combine(store.DataFolder, "pulls", $"{takenAt.LocalDateTime:yyyy-MM-dd_HHmmss}-imported"));
        foreach (var f in Directory.GetFiles(pullFolder, "MediaLibrary.sqlitedb*"))
            File.Copy(f, Path.Combine(dest.FullName, Path.GetFileName(f)), overwrite: true);
    }

    /// <summary>Reads a prototype snapshot file. Its IDs are phone IDs when it came from the phone's export.</summary>
    internal static LibraryRead ReadSnapshotJson(string path, out bool fromPhone)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        var takenAt = Date(root, "TakenLocal") ?? new DateTimeOffset(File.GetLastWriteTime(path));
        string source = Str(root, "Source");
        fromPhone = source.Contains("iPhone", StringComparison.OrdinalIgnoreCase);
        var tracks = new List<LibraryTrack>();
        foreach (var t in root.GetProperty("Tracks").EnumerateArray())
        {
            string id = Str(t, "Id").ToUpperInvariant();
            bool realId = id.Length == 16 && !id.StartsWith("K:", StringComparison.Ordinal);
            tracks.Add(new LibraryTrack
            {
                Source = fromPhone ? LibrarySource.Phone : LibrarySource.ITunes,
                PhonePid = fromPhone && realId ? id : null,
                ITunesPid = !fromPhone && realId ? id : null,
                Title = Str(t, "Name"),
                Artist = Str(t, "Artist"),
                Album = Str(t, "Album"),
                AlbumArtist = Str(t, "AlbumArtist"),
                Genre = Str(t, "Genre"),
                DurationMs = t.TryGetProperty("DurationMs", out var d) && d.TryGetInt64(out var ms) ? ms : 0,
                Plays = t.TryGetProperty("Plays", out var p) && p.TryGetInt32(out var n) ? Math.Max(0, n) : 0,
                LastPlayed = Date(t, "LastPlayed"),
                DateAdded = Date(t, "DateAdded"),
            });
        }
        return new LibraryRead(fromPhone ? LibrarySource.Phone : LibrarySource.ITunes, takenAt, tracks, [], path);
    }

    static DateTimeOffset? ReadTakenAt(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            return Date(doc.RootElement, "TakenLocal");
        }
        catch (JsonException) { return null; }
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

    static DateTimeOffset? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;

    static DateOnly? ParseDate(string s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static IEnumerable<string> Files(string dir, string pattern) => Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : [];
    static IEnumerable<string> Dirs(string dir) => Directory.Exists(dir) ? Directory.GetDirectories(dir) : [];
}
