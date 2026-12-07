using System.Diagnostics;
using System.Globalization;
using System.Text;
using MyRewound;

Console.OutputEncoding = Encoding.UTF8;

string command = "report";
string? libraryArg = null, dataArg = null, nameArg = null, keyArg = null;
int? year = null;
bool noOpen = false;
DateTime? asOf = null;

for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
    switch (a.ToLowerInvariant())
    {
        case "snapshot": case "report": command = a.ToLowerInvariant(); break;
        case "--library": case "-l": libraryArg = Next(); break;
        case "--data": dataArg = Next(); break;
        case "--name": nameArg = Next(); break;
        case "--key": keyArg = Next(); break;
        case "--year": case "-y": year = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--no-open": noOpen = true; break;
        case "--as-of": asOf = DateTime.ParseExact(Next(), "yyyy-MM-dd", CultureInfo.InvariantCulture); break; // testing aid
        case "--help": case "-h": case "/?": PrintHelp(); return 0;
        default: Console.WriteLine($"Unknown option: {a}"); PrintHelp(); return 2;
    }
}

try
{
    var store = new DataStore(dataArg);
    var config = store.LoadConfig();

    if (nameArg != null) config.Name = nameArg;
    var libPath = libraryArg ?? config.LibraryPath ?? LibraryLocator.Find();
    if (libPath is null || !File.Exists(libPath))
    {
        LibraryLocator.PrintNotFound(libPath);
        return 1;
    }
    config.LibraryPath = Path.GetFullPath(libPath);
    store.SaveConfig(config);

    var now = asOf?.Add(DateTime.Now.TimeOfDay) ?? DateTime.Now;

    Console.WriteLine($"Reading {libPath}");
    Snapshot current;
    if (MusicDbReader.IsMusicDb(libPath))
    {
        var key = store.ResolveKey(keyArg);
        if (key is null)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("Apple Music's library file is encrypted with a fixed 16-character key, which isn't included with MyRewound.");
            Console.ResetColor();
            Console.WriteLine("Run once with  --key <the key>  (it's saved to " + store.KeyPath + "),");
            Console.WriteLine("or put it in that file yourself, or set the MUSICDB_AES_KEY environment variable.");
            return 1;
        }
        current = MusicDbReader.Read(libPath, key, now);
        if (keyArg != null) store.SaveKey(keyArg);   // worked, so remember it for scheduled snapshots
    }
    else
    {
        current = LibraryReader.Read(libPath, now);
    }
    Console.WriteLine($"  {current.Tracks.Count:N0} songs, {current.Tracks.Sum(t => (long)t.Plays):N0} all-time plays");

    var snapPath = store.SaveSnapshot(current);
    var pruned = store.Prune(now);
    Console.WriteLine($"Snapshot saved: {snapPath}{(pruned > 0 ? $" ({pruned} old snapshots tidied)" : "")}");
    if (command == "snapshot") return 0;

    int y = year ?? now.Year;
    var report = new ReportBuilder(store).Build(y, current, config.Name);
    store.SaveReport(report);
    var htmlPath = store.SaveHtml(y, HtmlReport.Render(report));

    PrintSummary(report);
    Console.WriteLine();
    Console.WriteLine($"Report: {htmlPath}");

    if (!noOpen && OperatingSystem.IsWindows())
        Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
    return 0;
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"Error: {ex.Message}");
    Console.ResetColor();
    return 1;
}

static void PrintSummary(YearReport r)
{
    Console.WriteLine();
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine(r.Mode == "lifetime"
        ? $"=== {r.Year} Wrapped (all-time baseline) ==="
        : $"=== {r.Year} Wrapped ({r.BaselineDate:MMM d, yyyy} to {r.EndDate:MMM d, yyyy}) ===");
    Console.ResetColor();
    Console.WriteLine($"{r.TotalMinutes:N0} minutes · {r.TotalPlays:N0} plays · {r.UniqueSongs:N0} songs · {r.UniqueArtists:N0} artists");

    void Top(string title, List<RankedItem> items, int n)
    {
        Console.WriteLine();
        Console.WriteLine(title);
        foreach (var i in items.Take(n))
        {
            var chg = i.IsNew ? " NEW" : i.PrevRank is int p && p != i.Rank ? (p > i.Rank ? $" ▲{p - i.Rank}" : $" ▼{i.Rank - p}") : "";
            Console.WriteLine($"  {i.Rank,2}. {i.Title} — {i.Subtitle}  ({i.Plays:N0} plays){chg}");
        }
    }
    Top("Top songs", r.TopSongs, 10);
    Top("Top artists", r.TopArtists, 10);
}

static void PrintHelp()
{
    Console.WriteLine("""
MyRewound — your own Wrapped from your iTunes play counts

  MyRewound                      Snapshot your library and build this year's report (opens in your browser)
  MyRewound snapshot             Just save today's snapshot (for a scheduled task)
  MyRewound report --year 2027   Build the report for a specific year

Options
  --library "path"                      Library.musicdb (Apple Music) or iTunes Library.xml (remembered)
  --key <16 chars>                      Apple Music library key (saved to Documents\MyRewound\key.txt)
  --name Alex                           Name shown on the report (remembered)
  --data "folder"                       Where snapshots/reports live (default: Documents\MyRewound)
  --no-open                             Don't open the report when done
""");
}
