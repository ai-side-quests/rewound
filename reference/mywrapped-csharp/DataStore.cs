using System.Globalization;
using System.Text.Json;

namespace MyWrapped;

/// <summary>Keeps snapshots, reports and settings in Documents\MyWrapped.</summary>
public class DataStore
{
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    public string Root { get; }
    public string SnapshotDir => Path.Combine(Root, "snapshots");
    public string ReportDir => Path.Combine(Root, "reports");

    public DataStore(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs)) docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            root = Path.Combine(docs, "MyWrapped");
        }
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(SnapshotDir);
        Directory.CreateDirectory(ReportDir);
    }

    // ---- config ----
    string ConfigPath => Path.Combine(Root, "config.json");

    public AppConfig LoadConfig() =>
        File.Exists(ConfigPath) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath)) ?? new() : new();

    public void SaveConfig(AppConfig c) => File.WriteAllText(ConfigPath, JsonSerializer.Serialize(c, Pretty));

    // ---- Apple Music library key ----
    public string KeyPath => Path.Combine(Root, "key.txt");

    public string? ResolveKey(string? fromArgs)
    {
        if (!string.IsNullOrWhiteSpace(fromArgs)) return fromArgs.Trim();
        var env = Environment.GetEnvironmentVariable("MUSICDB_AES_KEY");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        foreach (var f in new[] { KeyPath, Path.Combine(AppContext.BaseDirectory, "key.txt") })
            if (File.Exists(f))
            {
                var k = File.ReadAllText(f).Trim();
                if (k.Length > 0) return k;
            }
        return null;
    }

    public void SaveKey(string key) => File.WriteAllText(KeyPath, key.Trim());

    // ---- snapshots (one per day) ----
    public record SnapshotInfo(DateTime Date, string Path);

    public string SaveSnapshot(Snapshot s)
    {
        var path = Path.Combine(SnapshotDir, $"snapshot-{s.TakenLocal:yyyy-MM-dd}.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Compact));
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    public List<SnapshotInfo> ListSnapshots()
    {
        var list = new List<SnapshotInfo>();
        foreach (var f in Directory.GetFiles(SnapshotDir, "snapshot-*.json"))
        {
            var stem = Path.GetFileNameWithoutExtension(f).Substring("snapshot-".Length);
            if (DateTime.TryParseExact(stem, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                list.Add(new SnapshotInfo(d, f));
        }
        return list.OrderBy(s => s.Date).ToList();
    }

    public Snapshot LoadSnapshot(string path) =>
        JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)) ?? throw new InvalidDataException($"Bad snapshot: {path}");

    /// <summary>
    /// Keeps every snapshot from the last 45 days, plus the first and last one of each older month.
    /// The snapshots nearest New Year's are the start/finish lines for each year's Wrapped.
    /// </summary>
    public int Prune(DateTime today)
    {
        int removed = 0;
        var old = ListSnapshots().Where(s => s.Date < today.Date.AddDays(-45));
        foreach (var month in old.GroupBy(s => (s.Date.Year, s.Date.Month)))
        {
            var ordered = month.OrderBy(s => s.Date).ToList();
            foreach (var s in ordered.Skip(1).Take(Math.Max(0, ordered.Count - 2)))
            {
                File.Delete(s.Path);
                removed++;
            }
        }
        return removed;
    }

    /// <summary>The snapshot nearest New Year's Day of <paramref name="year"/> (within about a month either side).</summary>
    public SnapshotInfo? NearestToNewYear(int year, DateTime? exclude = null, DateTime? after = null)
    {
        var jan1 = new DateTime(year, 1, 1);
        return ListSnapshots()
            .Where(s => s.Date >= jan1.AddDays(-45) && s.Date < jan1.AddDays(31))
            .Where(s => exclude is null || s.Date != exclude.Value.Date)
            .Where(s => after is null || s.Date > after.Value.Date)
            .OrderBy(s => Math.Abs((s.Date - jan1).TotalDays))
            .ThenBy(s => s.Date)               // on a tie, prefer the one before New Year's
            .FirstOrDefault();
    }

    // ---- reports ----
    public string SaveReport(YearReport r)
    {
        var path = Path.Combine(ReportDir, $"{r.Year}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(r, Pretty));
        return path;
    }

    public YearReport? LoadReport(int year)
    {
        var path = Path.Combine(ReportDir, $"{year}.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<YearReport>(File.ReadAllText(path)) : null;
    }

    public string SaveHtml(int year, string html)
    {
        var path = Path.Combine(ReportDir, $"Wrapped {year}.html");
        File.WriteAllText(path, html);
        return path;
    }
}
