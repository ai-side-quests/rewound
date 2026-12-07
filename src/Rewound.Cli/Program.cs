using System.Reflection;
using System.Text;
using System.Text.Json;
using Rewound.Core.Counting;
using Rewound.Core.Diagnostics;
using Rewound.Core.Library;
using Rewound.Core.Migration;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;
using Rewound.Device;

namespace Rewound.Cli;

/// <summary>
/// Rewound's command line (milestone 1). Reads from the phone (never writes to it) and from iTunes (never writes to it
/// either, in this milestone), and keeps everything in the profile's data folder.
/// </summary>
public static class Program
{
    const string Usage = """
        Rewound: your year in music, from your own iPhone and iTunes library.

        Usage: rewound [--data <folder>] <command> [options]

          status                      What Rewound has: snapshots, songs, linked phones
          devices                     Phones Apple Mobile Device Service can see right now
          link [--new-phone]          Link the connected phone to this profile
          snapshot [options]          Record every song's play count now
              --phone-only | --itunes-only
              --itunes-from auto|com|xml   (auto: live iTunes if it's open, else its shared XML)
              --kind manual|start_of_year|year_end
              --dry-run               Read and match, but save nothing
          migrate [--from <folder>] [--dry-run]
                                      Import the MyWrapped prototype's data (it is only read)
          wrapped [--year N] [--end <snapshot id>] [--out <file>] [--save]
                                      Build the year's Rewind as JSON
          finalize --year N           Save this year's Rewind as the one next year compares with
          exclude list | add <artist|track|playlist> <value> | remove <kind> <value>
          profile [--name <name>] [--count-source max|phone|itunes]
          diagnose [--out <zip>]      Diagnostic file: database layout and log, no personal data

        The data folder is Documents\Rewound unless --data or REWOUND_DATA says otherwise.
        """;

    [STAThread]   // iTunes COM
    public static int Main(string[] argv)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var args = new Args(argv);
        string dataFolder = args.Option("--data") ?? Environment.GetEnvironmentVariable("REWOUND_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rewound");
        string? command = args.Next();
        if (command is null or "help" or "--help" or "-h") { Console.WriteLine(Usage); return command is null ? 2 : 0; }

        try
        {
            AppLog.Initialize(dataFolder);
            AppLog.Info($"rewound {string.Join(' ', argv)}");
            using var store = RewoundStore.Open(dataFolder);
            return command switch
            {
                "status" => Status(store),
                "devices" => Devices(store),
                "link" => Link(store, args),
                "snapshot" => Snapshot(store, args),
                "migrate" => Migrate(store, args),
                "wrapped" => Wrapped(store, args),
                "finalize" => Finalize(store, args),
                "exclude" => Exclude(store, args),
                "profile" => Profile(store, args),
                "diagnose" => Diagnose(store, args),
                "phone-test" => PhoneTest(args),
                _ => Fail($"Unknown command \"{command}\". Run \"rewound help\" for the list."),
            };
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or PhoneSchemaException
                                      or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Error("Command failed.", e);
            return Fail(e.Message);
        }
    }

    // ------------------------------------------------------------------ status

    static int Status(RewoundStore store)
    {
        var snapshots = store.Snapshots();
        var tracks = store.Tracks();
        Console.WriteLine($"Data folder: {store.DataFolder}");
        Console.WriteLine($"Profile:     {store.GetSetting("profile_name") ?? "(no name yet: rewound profile --name <name>)"}");
        Console.WriteLine($"Counts:      {CountSourceSetting(store)}");
        Console.WriteLine();
        var devices = store.Devices();
        Console.WriteLine(devices.Count == 0 ? "No phone linked yet (rewound link)." : "Phones:");
        foreach (var d in devices)
            Console.WriteLine($"  {d.Name}{(d.Udid is null ? " (not linked to a real phone yet)" : "")}{(d.RetiredAt is { } r ? $", replaced {r.LocalDateTime:MM/dd/yyyy}" : "")}");
        Console.WriteLine();
        Console.WriteLine($"{snapshots.Count} snapshot{(snapshots.Count == 1 ? "" : "s")}, {tracks.Count:N0} song{(tracks.Count == 1 ? "" : "s")} known.");
        foreach (var s in snapshots.TakeLast(10))
        {
            var obs = store.Observations(s.Id);
            Console.WriteLine($"  #{s.Id,-4} {s.TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt}  {s.Source,-6} {s.Kind,-13} {obs.Count,6:N0} songs");
        }
        var resets = store.ResetEvents();
        foreach (var r in resets) Console.WriteLine($"  Reset noticed {r.DetectedAt.LocalDateTime:MM/dd/yyyy}: {r.Reason}");
        int excluded = store.Exclusions().Count;
        if (excluded > 0) Console.WriteLine($"{excluded} exclusions (rewound exclude list).");
        return 0;
    }

    // ------------------------------------------------------------------ phones

    static int Devices(RewoundStore store)
    {
        var connected = Usbmux.ListDevices();
        if (connected.Count == 0) { Console.WriteLine("No phone connected. Plug it in and unlock it."); return 1; }
        foreach (var d in connected)
        {
            var linked = store.DeviceByUdid(d.Udid);
            string name = TryName(d) ?? "(locked or not trusted)";
            Console.WriteLine($"{name}  {d.ConnectionType}  {(linked != null ? "linked to this profile" : "not linked")}");
        }
        return 0;
    }

    static int Link(RewoundStore store, Args args)
    {
        bool newPhone = args.Flag("--new-phone");
        var device = PickConnected() ?? throw new IOException("No phone connected. Plug it in, unlock it, and try again.");
        string name = TryName(device) ?? throw new IOException("Couldn't talk to the phone. Unlock it and tap Trust if it asks.");

        if (store.DeviceByUdid(device.Udid) is { } existing)
        {
            Console.WriteLine($"\"{existing.Name}\" is already linked.");
            return 0;
        }
        var active = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).ToList();
        var imported = store.Devices().FirstOrDefault(d => d.Udid is null && d.RetiredAt is null);
        var now = DateTimeOffset.Now;

        if (active.Count > 0 && !newPhone)
            return Fail($"\"{active[0].Name}\" is already linked. If this is a new phone, run: rewound link --new-phone");

        if (imported != null && active.Count == 0 && !newPhone)
        {
            // The prototype's data came from this profile's phone; adopt it so its history continues on this phone.
            store.UpdateDevice(imported.Id, device.Udid, name);
            Console.WriteLine($"Linked \"{name}\". The history imported from MyWrapped now belongs to it.");
            return 0;
        }

        store.InTransaction(() =>
        {
            foreach (var old in active.Concat(imported is null ? [] : [imported])) store.RetireDevice(old.Id, now);
            var added = store.AddDevice(device.Udid, name, now);
            if (active.Count > 0 || imported != null) store.InsertResetEvent(added.Id, now, null, "New phone linked");
            return added;
        });
        Console.WriteLine(newPhone ? $"Linked the new phone \"{name}\". Your history carries on." : $"Linked \"{name}\".");
        return 0;
    }

    static UsbmuxDevice? PickConnected(string? udid = null)
    {
        var devices = Usbmux.ListDevices();
        if (udid != null) return devices.FirstOrDefault(d => d.Udid == udid);
        return devices.FirstOrDefault(d => d.ConnectionType == "USB") ?? devices.FirstOrDefault();
    }

    static string? TryName(UsbmuxDevice d)
    {
        try { using var c = PhoneConnection.Open(d); return c.Name; }
        catch (IOException) { return null; }
    }

    // ------------------------------------------------------------------ snapshot

    static int Snapshot(RewoundStore store, Args args)
    {
        bool phoneOnly = args.Flag("--phone-only"), itunesOnly = args.Flag("--itunes-only"), dryRun = args.Flag("--dry-run");
        string itunesFrom = args.Option("--itunes-from") ?? "auto";
        string kind = args.Option("--kind") ?? SnapshotKinds.Manual;
        if (!SnapshotKinds.All.Contains(kind) || kind == SnapshotKinds.Migration) return Fail($"Unknown snapshot kind \"{kind}\".");
        if (phoneOnly && itunesOnly) return Fail("Choose --phone-only or --itunes-only, not both.");

        LibraryRead? phone = null;
        DeviceRow? device = null;
        if (!itunesOnly)
        {
            var linked = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).ToList();
            var connected = Usbmux.ListDevices();
            var match = connected.FirstOrDefault(c => linked.Any(l => l.Udid == c.Udid));
            if (match is null)
            {
                string why = linked.Count == 0 ? "No phone is linked yet (rewound link)." : $"\"{linked[0].Name}\" isn't connected.";
                if (phoneOnly) return Fail(why);
                Console.WriteLine($"{why} Taking an iTunes-only snapshot.");
            }
            else
            {
                device = linked.First(l => l.Udid == match.Udid);
                Console.WriteLine($"Reading the music database from \"{device.Name}\"...");
                string pullRoot = dryRun ? Directory.CreateTempSubdirectory("rewound-dry-").FullName : store.DataFolder;
                var pulled = PhonePuller.Pull(match, pullRoot);
                if (pulled.DeviceName != device.Name) store.UpdateDevice(device.Id, device.Udid, pulled.DeviceName);
                phone = PhoneLibraryReader.Read(pulled.Folder, pulled.PulledAt);
                Console.WriteLine($"  {phone.Tracks.Count:N0} songs, {phone.Tracks.Count(t => t.Plays > 0):N0} played, {phone.Playlists.Count} playlists (iOS {pulled.IosVersion}).");
                if (dryRun) Directory.Delete(pullRoot, recursive: true);
            }
        }

        LibraryRead? itunes = null;
        if (!phoneOnly)
        {
            itunes = ReadITunes(itunesFrom);
            if (itunes != null)
                Console.WriteLine($"  iTunes: {itunes.Tracks.Count:N0} songs, {itunes.Tracks.Count(t => t.Plays > 0):N0} played, {itunes.Playlists.Count} playlists ({itunes.Origin}).");
            else if (itunesOnly || phone is null)
                return Fail("Couldn't read iTunes: it isn't open, and its shared library XML wasn't found.");
            else
                Console.WriteLine("  iTunes isn't open and its shared XML wasn't found, so this is a phone-only snapshot.");
        }
        if (phone is null && itunes is null) return Fail("Nothing to read.");

        if (dryRun)
        {
            var pairs = SnapshotService.Preview(phone?.Tracks ?? [], itunes?.Tracks ?? []);
            Console.WriteLine($"Dry run: {pairs.Total:N0} songs; {pairs.ById:N0} matched phone↔iTunes by ID, {pairs.ByName:N0} by name; " +
                              $"{pairs.PhoneOnly:N0} only on the phone, {pairs.ITunesOnly:N0} only in iTunes. Nothing was saved.");
            return 0;
        }

        var result = new SnapshotService(store).Take(new SnapshotRequest(phone, itunes, device, kind));
        Console.WriteLine($"Snapshot #{result.Snapshot.Id} saved ({result.Snapshot.Source}): {result.Tracks:N0} songs, {result.NewTracks:N0} new to Rewound.");
        if (phone != null && itunes != null)
            Console.WriteLine($"  Matched phone↔iTunes: {result.PairedById:N0} by ID, {result.PairedByName:N0} by name; " +
                              $"{result.PhoneOnly:N0} only on the phone, {result.ITunesOnly:N0} only in iTunes.");
        foreach (var w in result.Warnings) Console.WriteLine($"  Note: {w}");
        AppLog.Info($"Snapshot #{result.Snapshot.Id}: {result.Tracks} songs, {result.NewTracks} new.");
        return 0;
    }

    static LibraryRead? ReadITunes(string from)
    {
        if (from is "com" || (from is "auto" && ITunesComReader.IsITunesRunning()))
        {
            Console.WriteLine("Reading iTunes...");
            try
            {
                return ITunesComReader.Read();
            }
            catch (System.Runtime.InteropServices.COMException ex) when (from is "auto")
            {
                // e.g. CO_E_SERVER_EXEC_FAILURE when iTunes has a dialog open or doesn't answer automation.
                Console.WriteLine($"  iTunes didn't answer (error 0x{ex.HResult:X8}). Using its shared library file instead.");
                AppLog.Error("iTunes COM failed; falling back to the XML.", ex);
            }
        }
        if (from is "xml" or "auto" && ITunesXmlReader.Find() is { } xml)
        {
            Console.WriteLine($"Reading iTunes' shared library file ({File.GetLastWriteTime(xml):MM/dd/yyyy h:mm tt})...");
            return ITunesXmlReader.Read(xml);
        }
        if (from is not ("auto" or "com" or "xml")) throw new ArgumentException($"--itunes-from must be auto, com or xml, not \"{from}\".");
        return null;
    }

    // ------------------------------------------------------------------ migrate

    static int Migrate(RewoundStore store, Args args)
    {
        string from = args.Option("--from") ?? PrototypeImporter.DefaultFolder;
        var importer = new PrototypeImporter(store);
        var plan = importer.Plan(from);
        Console.WriteLine($"MyWrapped data in {plan.From} (read only, nothing there is changed):");
        foreach (var item in plan.Items)
            Console.WriteLine($"  {item.Description}{(item.AlreadyImported ? "  (already imported)" : "")}");
        Console.WriteLine($"  {plan.Reports.Count} report files");
        if (plan.Items.All(i => i.AlreadyImported)) { Console.WriteLine("Nothing new to import."); return 0; }
        if (args.Flag("--dry-run")) { Console.WriteLine("Dry run: nothing was imported."); return 0; }

        var results = importer.Import(plan, Console.WriteLine);
        Console.WriteLine($"Done: {results.Count} snapshot{(results.Count == 1 ? "" : "s")} imported.");
        return 0;
    }

    // ------------------------------------------------------------------ wrapped

    static int Wrapped(RewoundStore store, Args args)
    {
        var report = BuildReport(store, args);
        string json = JsonSerializer.Serialize(report, WrappedBuilder.Json);
        string outFile = args.Option("--out") ?? Path.Combine(store.DataFolder, "exports", $"Rewind {report.Year}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        File.WriteAllText(outFile, json, new UTF8Encoding(false));
        if (args.Flag("--save")) store.SaveReport(new ReportRow(report.Year, report.GeneratedAt, false, json));

        PrintSummary(report);
        Console.WriteLine();
        Console.WriteLine($"Saved {outFile}");
        return 0;
    }

    static int Finalize(RewoundStore store, Args args)
    {
        if (args.Option("--year") is null) return Fail("Say which year: rewound finalize --year 2026");
        var report = BuildReport(store, args);
        string json = JsonSerializer.Serialize(report, WrappedBuilder.Json);
        store.SaveReport(new ReportRow(report.Year, report.GeneratedAt, true, json));
        store.FinalizeReport(report.Year, report.GeneratedAt);
        Console.WriteLine($"{report.Year} is finalized: next year's Rewind will compare against it (snapshot #{report.Period.EndSnapshotId}).");
        return 0;
    }

    static WrappedReport BuildReport(RewoundStore store, Args args)
    {
        var snapshots = store.Snapshots();
        if (snapshots.Count == 0) throw new InvalidOperationException("There are no snapshots yet. Run \"rewound snapshot\" or \"rewound migrate\" first.");
        int year = args.Option("--year") is { } y ? int.Parse(y) : snapshots[^1].TakenAt.LocalDateTime.Year;
        long? end = args.Option("--end") is { } e ? long.Parse(e.TrimStart('#')) : null;
        return new WrappedBuilder(store).Build(new WrappedOptions { Year = year, EndSnapshotId = end, CountSource = CountSourceSetting(store) });
    }

    static void PrintSummary(WrappedReport r)
    {
        Console.WriteLine($"Rewind {r.Year}{(r.Profile is { } p ? $" for {p}" : "")}: " +
            (r.Mode == "firstYear" ? "first year (no New Year's snapshot)" : $"{r.Period.From.LocalDateTime:MM/dd/yyyy} to {r.Period.To.LocalDateTime:MM/dd/yyyy}"));
        if (r.Mode == "firstYear")
        {
            Console.WriteLine($"  Songs added this year: {r.Totals.Minutes:N0} minutes ({r.Totals.Hours:N0} hours), {r.Totals.Plays:N0} plays of {r.Totals.Songs:N0} songs");
            Console.WriteLine($"  Older songs still playing: {r.Totals.AllTimeMinutesOfOlderSongs:N0} minutes all-time");
        }
        else
        {
            Console.WriteLine($"  {r.Totals.Minutes:N0} minutes ({r.Totals.Hours:N0} hours), {r.Totals.Plays:N0} plays, {r.Totals.Songs:N0} songs, {r.Totals.Artists:N0} artists" +
                (r.Totals.MinutesChangePercent is { } pc ? $", {pc:+0;-0}% vs last year" : ""));
        }
        PrintList(r.TopListsFrom == "allTime" ? "Top songs (all-time plays)" : "Top songs", r.TopSongs);
        PrintList("Top artists", r.TopArtists);
        if (r.AllTimeFavorites is { Count: > 0 } fav && r.TopListsFrom != "allTime") PrintList("All-time favorites (still playing)", fav);
        if (r.MostObsessed.Count > 0)
        {
            Console.WriteLine("  Most obsessed:");
            foreach (var o in r.MostObsessed.Take(5))
                Console.WriteLine($"    {o.Rank,2}. {o.Title} – {o.Subtitle}: {o.Plays} plays in {o.DaysOwned} days ({o.PlaysPerDay:0.0} a day)");
        }
        if (r.Discovery.BiggestMonth is { } bm)
            Console.WriteLine($"  Biggest month for new music: {new DateTime(r.Year, bm.Month, 1):MMMM} ({bm.NewSongs} songs, {bm.NewArtists.Count} new artists)");
        foreach (var n in r.Notes) Console.WriteLine($"  * {n}");
    }

    static void PrintList(string title, List<RankedItem> items)
    {
        if (items.Count == 0) return;
        Console.WriteLine($"  {title}:");
        foreach (var i in items.Take(5))
            Console.WriteLine($"    {i.Rank,2}. {i.Title} – {i.Subtitle}: {i.Plays:N0} plays" +
                (i.IsNew ? "  NEW" : i.PreviousRank is { } pr && pr != i.Rank ? (pr > i.Rank ? $"  ▲{pr - i.Rank}" : $"  ▼{i.Rank - pr}") : ""));
    }

    // ------------------------------------------------------------------ settings

    static int Exclude(RewoundStore store, Args args)
    {
        string action = args.Next() ?? "list";
        if (action == "list")
        {
            var rows = store.Exclusions();
            Console.WriteLine(rows.Count == 0 ? "Nothing is excluded." : string.Join(Environment.NewLine, rows.Select(r => $"{r.Kind,-8} {r.Value}")));
            return 0;
        }
        string kind = args.Next() ?? "";
        string value = string.Join(' ', args.Rest()).Trim();
        if (!ExclusionKinds.All.Contains(kind) || value.Length == 0) return Fail("Usage: rewound exclude add|remove artist|track|playlist <value>");
        if (kind == ExclusionKinds.Track && !value.Contains('|') && !value.StartsWith("id:"))
        {
            // A song by title: store its track key, so the exclusion survives metadata matching.
            var found = store.Tracks().Where(t => t.Title.Equals(value, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count != 1)
                return Fail(found.Count == 0 ? $"No song called \"{value}\"." : $"{found.Count} songs are called \"{value}\": use id:<n> or artist|title|album.");
            value = found[0].Key;
        }
        if (action == "add") { store.AddExclusion(kind, value); Console.WriteLine($"Excluded {kind} \"{value}\"."); return 0; }
        if (action == "remove") { Console.WriteLine(store.RemoveExclusion(kind, value) ? "Removed." : "That wasn't excluded."); return 0; }
        return Fail($"Unknown exclude action \"{action}\".");
    }

    static int Profile(RewoundStore store, Args args)
    {
        if (args.Option("--name") is { } name) store.SetSetting("profile_name", name.Trim());
        if (args.Option("--count-source") is { } cs)
        {
            if (cs is not ("max" or "phone" or "itunes")) return Fail("--count-source must be max, phone or itunes.");
            store.SetSetting("count_source", cs);
        }
        Console.WriteLine($"Name: {store.GetSetting("profile_name") ?? "(not set)"}; counts: {CountSourceSetting(store)}");
        return 0;
    }

    static CountSource CountSourceSetting(RewoundStore store) => store.GetSetting("count_source") switch
    {
        "phone" => CountSource.PhoneOnly,
        "itunes" => CountSource.ITunesOnly,
        _ => CountSource.Max,
    };

    static int Diagnose(RewoundStore store, Args args)
    {
        string outFile = args.Option("--out") ?? Path.Combine(store.DataFolder, $"Rewound diagnostic {DateTime.Now:yyyy-MM-dd HHmmss}.zip");
        var latestPull = new DirectoryInfo(Path.Combine(store.DataFolder, "pulls")) is { Exists: true } d
            ? d.GetDirectories().OrderByDescending(x => x.Name).FirstOrDefault()?.FullName : null;
        Diagnostic.Create(outFile, latestPull, AppLog.FilePath, Version);
        Console.WriteLine($"Saved {outFile}");
        Console.WriteLine("It holds the phone database's layout (table and column names, counts) and the log. No song or playlist names.");
        return 0;
    }

    static int PhoneTest(Args args)
    {
        string outDir = args.Next() ?? throw new ArgumentException("Usage: rewound phone-test <output folder>");
        var device = PickConnected() ?? throw new IOException("No phone connected.");
        using var phone = PhoneConnection.Open(device);
        var files = phone.PullMusicDatabase(new DirectoryInfo(outDir));
        Console.WriteLine($"\"{phone.Name}\" (iOS {phone.IosVersion}): copied {files.Sum(f => f.Length):N0} bytes to {outDir}.");
        return 0;
    }

    // ------------------------------------------------------------------ plumbing

    static string Version => typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

    static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    /// <summary>Minimal argument reader: options anywhere, positional words in order.</summary>
    sealed class Args
    {
        readonly List<string> _words = [];
        readonly Dictionary<string, string?> _options = new(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> Flags = ["--phone-only", "--itunes-only", "--dry-run", "--save", "--new-phone"];
        int _next;

        public Args(string[] argv)
        {
            for (int i = 0; i < argv.Length; i++)
            {
                var a = argv[i];
                if (a.StartsWith("--", StringComparison.Ordinal) && a.Length > 2)
                {
                    if (Flags.Contains(a)) _options[a] = null;
                    else _options[a] = i + 1 < argv.Length ? argv[++i] : throw new ArgumentException($"{a} needs a value.");
                }
                else _words.Add(a);
            }
        }

        public string? Option(string name) => _options.TryGetValue(name, out var v) ? v : null;
        public bool Flag(string name) => _options.ContainsKey(name);
        public string? Next() => _next < _words.Count ? _words[_next++] : null;
        public IEnumerable<string> Rest() { while (_next < _words.Count) yield return _words[_next++]; }
    }
}
