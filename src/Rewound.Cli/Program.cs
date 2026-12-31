using System.Reflection;
using System.Text;
using System.Text.Json;
using Rewound.Core.Counting;
using Rewound.Core.Diagnostics;
using Rewound.Core.Friends;
using Rewound.Core.Health;
using Rewound.Core.Library;
using Rewound.Core.Migration;
using Rewound.Core.Playlists;
using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Core.Streaming;
using Rewound.Core.Sync;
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
              --wait-phone            Wait up to 2 minutes for the phone (it naps on Wi-Fi)
          migrate [--from <folder>] [--dry-run]
                                      Import the MyRewound prototype's data (it is only read)
          wrapped [--year N] [--end <snapshot id>] [--out <file>] [--save]
                                      Build the year's Rewind as JSON
          alltime [--out <file>]      Build the all-time Rewind as JSON: every play the counters remember,
                                      what you found each year, and the recorded years side by side
          finalize --year N           Save this year's Rewind as the one next year compares with
          health [--all]              Check the library: missing files, cloud-only purchases, damaged MP3s,
                                      songs the phone can't play, missing details (changes nothing)
          repair-mp3 [--apply]        Cut the junk out of the damaged MP3s the last health check found. Without
                                      --apply it's a dry run; with it, each original is kept as a .bak
          push-plays [--apply]        Raise iTunes play counts to your iPhone's for songs iTunes can't update when
                                      it syncs (iTunes must be open). Without --apply it's a dry run
          playlists [--year N] [--songs] [--apply] [--on|--off|--recreate <kind>]
                                      Make or refresh Rewound's own playlists in iTunes from the year's Rewind
                                      (iTunes must be open). Without --apply it's a dry run. Kinds: Top50,
                                      MostObsessed, YearByMonth, NewDiscoveries, Comebacks, ForgottenFavorites,
                                      MostSkipped
          put-back [--apply]          Songs you added to a playlist on your iPhone that a sync took out again: put
                                      them back in the iTunes playlist (iTunes must be open). Without --apply
                                      it's a dry run
          exclude list | add <artist|track|playlist> <value> | remove <kind> <value>
          streaming [status] | add <zip|folder> | on | off | holidays [in|out] | remove
                                      Your own Spotify listening, from Spotify's "Download your data", counted with
                                      your library's plays (Rewound playlists stay library-only). "holidays out"
                                      leaves out Christmas, Halloween and other holiday songs, found by title
          share-file [--year N] [--name <name>] [--out <file>]
                                      Your year's highlights as a share file (Name 2026.rewound) to send to friends:
                                      top 50s, totals and minutes by month; no library, paths or device IDs
          friends [list] [--year N] | add <file|zip|folder> [--name <name>] [--year N] | remove <id>
                                      Friends to compare with: their share file, or their Spotify data download
                                      (the zip or its folder; --name says whose it is)
          compare [--year N] [--with <name>]
                                      You and your friends side by side: taste match, leaderboard, group anthem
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
                "alltime" => AllTime(store, args),
                "finalize" => Finalize(store, args),
                "health" => Health(store, args),
                "repair-mp3" => RepairMp3(store, args),
                "push-plays" => PushPlays(store, args),
                "playlists" => Playlists(store, args),
                "put-back" => PutBack(store, args),
                "exclude" => Exclude(store, args),
                "streaming" => Streaming(store, args),
                "share-file" => ShareFileCommand(store, args),
                "friends" => Friends(store, args),
                "compare" => Compare(store, args),
                "profile" => Profile(store, args),
                "diagnose" => Diagnose(store, args),
                "phone-test" => PhoneTest(store, args),
                _ => Fail($"Unknown command \"{command}\". Run \"rewound help\" for the list."),
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or PhoneSchemaException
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
        Console.WriteLine($"Profile:     {ProfileSettings.Name(store) ?? "(no name yet: rewound profile --name <name>)"}");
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
        var connected = PhoneLinker.Connected(store);
        if (connected.Count == 0) { Console.WriteLine("No phone connected. Plug it in and unlock it."); return 1; }
        foreach (var p in connected)
            Console.WriteLine($"{p.Name ?? "(locked or not trusted)"}  {p.Device.ConnectionType}  {(p.Linked != null ? "linked to this profile" : "not linked")}");
        return 0;
    }

    static int Link(RewoundStore store, Args args)
    {
        var phone = PhoneLinker.Connected(store).FirstOrDefault()
            ?? throw new IOException("No phone connected. Plug it in, unlock it, and try again.");
        var result = PhoneLinker.Link(store, phone, args.Flag("--new-phone"));
        if (result.Outcome == LinkOutcome.OtherPhoneLinked)
            return Fail($"{result.Message} Run: rewound link --new-phone");
        Console.WriteLine(result.Message);
        return 0;
    }

    // ------------------------------------------------------------------ snapshot

    static int Snapshot(RewoundStore store, Args args)
    {
        var options = new SnapshotOptions
        {
            PhoneOnly = args.Flag("--phone-only"),
            ITunesOnly = args.Flag("--itunes-only"),
            ITunesFrom = args.Option("--itunes-from") ?? "auto",
            Kind = args.Option("--kind") ?? SnapshotKinds.Manual,
            DryRun = args.Flag("--dry-run"),
            PhonePatience = args.Flag("--wait-phone") ? PhoneFinder.WifiPatience : TimeSpan.Zero,
        };
        new SnapshotRunner(store).Run(options, new ConsoleReporter());
        return 0;
    }

    /// <summary>Prints a snapshot's steps and messages.</summary>
    sealed class ConsoleReporter : ISnapshotReporter
    {
        public void Step(string name) => Console.WriteLine($"{name}...");
        public void Info(string message) => Console.WriteLine($"  {message}");
        public void Warn(string message) => Console.WriteLine($"  Note: {message}");
    }

    // ------------------------------------------------------------------ health

    static int Health(RewoundStore store, Args args)
    {
        var report = HealthRunner.Run(store.DataFolder, new ConsoleReporter());
        int limit = args.Flag("--all") ? int.MaxValue : 10;
        Console.WriteLine();
        Console.WriteLine($"Checked {report.ITunesSongs:N0} iTunes songs ({report.Mp3sChecked:N0} MP3 files opened) and {report.PhoneSongs:N0} on the phone.");
        if (report.Issues.Count == 0) { Console.WriteLine("Everything looks healthy."); return 0; }
        foreach (var kind in Enum.GetValues<HealthIssueKind>())
        {
            var list = report.Of(kind).ToList();
            if (list.Count == 0) continue;
            Console.WriteLine();
            Console.WriteLine($"{HealthTitle(kind)}: {list.Count:N0}");
            foreach (var i in list.Take(limit))
            {
                Console.WriteLine($"  {(i.Artist.Length > 0 ? i.Artist : "(no artist)")} - {i.Title}{(i.Plays > 0 ? $" ({i.Plays:N0} plays)" : "")}");
                Console.WriteLine($"      {i.Detail}");
                if (i.Path != null) Console.WriteLine($"      {i.Path}");
            }
            if (list.Count > limit) Console.WriteLine($"  ...and {list.Count - limit:N0} more (--all lists them).");
        }
        Console.WriteLine();
        Console.WriteLine($"Nothing was changed. Saved to {Path.Combine(store.DataFolder, HealthReport.FileName)}.");
        return 0;
    }

    static int RepairMp3(RewoundStore store, Args args)
    {
        bool apply = args.Flag("--apply");
        var report = HealthReport.Load(store.DataFolder);
        if (report is null) return Fail("Run \"rewound health\" first: repairs work from its list.");
        var damaged = report.Of(HealthIssueKind.DamagedMp3).Where(i => i.Path != null).ToList();
        if (damaged.Count == 0) { Console.WriteLine("The last health check found no damaged MP3s."); return 0; }

        Console.WriteLine(apply ? "Repairing damaged MP3s (each original is kept as a .bak)..." : "Dry run: nothing will be changed.");
        var repaired = new List<string>();
        int failed = 0;
        foreach (var i in damaged)
        {
            var r = Mp3Repair.Repair(i.Path!, apply);
            Console.WriteLine($"  {(i.Artist.Length > 0 ? i.Artist : "(no artist)")} - {i.Title}");
            Console.WriteLine($"      {r.Path}");
            if (!r.Ok) { failed++; Console.WriteLine($"      Skipped: {r.Error}"); continue; }
            Console.WriteLine(apply
                ? $"      Repaired: cut {r.JunkBytes:N0} bytes ({r.OldSize:N0} to {r.NewSize:N0}). Original: {r.BackupPath}"
                : $"      Would cut {r.JunkBytes:N0} bytes ({r.OldSize:N0} to {r.NewSize:N0}). The repaired copy was checked and deleted.");
            if (apply) repaired.Add(r.Path);
        }
        if (repaired.Count > 0)
        {
            report.Without(HealthIssueKind.DamagedMp3, repaired).Save(store.DataFolder);
            AppLog.Info($"Repaired {repaired.Count} MP3s; {failed} skipped.");
        }
        Console.WriteLine();
        Console.WriteLine(apply
            ? $"{repaired.Count} repaired, {failed} skipped. If a song doesn't play right, delete it and rename its .bak back."
            : $"{damaged.Count - failed} can be repaired, {failed} can't. Run with --apply to repair them.");
        if (apply && repaired.Count > 0)
            Console.WriteLine("iTunes won't send the repaired files to your iPhone by itself: on the phone, remove each song's download " +
                              "(long-press it, Remove > Remove Download), then sync. Until then the phone's old copy still fails, " +
                              "and each try counts as a play.");
        return failed > 0 ? 1 : 0;
    }

    // ------------------------------------------------------------------ push-plays

    static int PushPlays(RewoundStore store, Args args)
    {
        bool apply = args.Flag("--apply");
        var plan = PlayPushPlanner.Plan(store);
        Console.WriteLine($"From snapshot #{plan.Snapshot.Id} ({plan.Snapshot.TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt}).");
        Console.WriteLine($"  {plan.Linked:N0} songs with more plays on the phone are linked to iTunes, so its next sync adds them; they're left alone.");
        foreach (var h in plan.Held)
            Console.WriteLine($"  Held back: {h.Artist} - {h.Title} (iTunes {h.ITunesPlays:N0}, phone {h.PhonePlays:N0}). {h.Reason}");
        if (plan.Items.Count == 0) { Console.WriteLine("Nothing to push: iTunes is up to date."); return 0; }

        if (!apply && !ITunesComReader.IsITunesRunning())
        {
            Console.WriteLine($"{plan.Items.Count:N0} songs have more plays on the phone than in iTunes (as of that snapshot):");
            foreach (var i in plan.Items) Console.WriteLine($"  {i.ITunesPlays,5:N0} -> {i.PhonePlays,-5:N0} {i.Artist} - {i.Title}");
            Console.WriteLine("iTunes isn't open, so this is from the snapshot only. Open iTunes and run it again to check each song there.");
            return 0;
        }
        Console.WriteLine(apply ? $"Raising {plan.Items.Count:N0} iTunes play counts..." : $"Dry run for {plan.Items.Count:N0} songs: nothing will be changed.");
        var results = ITunesPlayWriter.Push(plan.Items, apply);
        foreach (var r in results)
        {
            string name = $"{r.Item.Artist} - {r.Item.Title}";
            Console.WriteLine(r.Outcome switch
            {
                PlayPushOutcome.Raised => $"  {r.Before,5:N0} -> {r.After,-5:N0} {name}{(r.DateChanged ? " (and last played)" : "")}",
                PlayPushOutcome.WouldRaise => $"  {r.Before,5:N0} -> {r.After,-5:N0} {name}{(r.DateChanged ? " (and last played)" : "")}",
                PlayPushOutcome.UpToDate => $"  up to date ({r.Before:N0}) {name}",
                _ => $"  Skipped: {name}. {r.Detail}",
            });
        }
        int changed = results.Count(r => r.Outcome is PlayPushOutcome.Raised or PlayPushOutcome.WouldRaise);
        int skipped = results.Count(r => !r.Ok);
        Console.WriteLine();
        Console.WriteLine(apply
            ? $"Raised {changed:N0}, skipped {skipped:N0}."
            : $"{changed:N0} would be raised, {skipped:N0} skipped. Run with --apply to raise them.");
        if (apply) AppLog.Info($"Play-count push: raised {changed}, skipped {skipped}, from snapshot #{plan.Snapshot.Id}.");
        return skipped > 0 ? 1 : 0;
    }

    static int Playlists(RewoundStore store, Args args)
    {
        var report = BuildReport(store, args, includeStreaming: false);
        RewoundPlaylistKind Kind(string value) => Enum.TryParse<RewoundPlaylistKind>(value, ignoreCase: true, out var k)
            ? k : throw new ArgumentException($"There's no playlist kind \"{value}\".");
        if (args.Option("--on") is { } on) { RewoundPlaylists.SetOn(store, Kind(on), true); Console.WriteLine($"{Kind(on)} is on."); return 0; }
        if (args.Option("--off") is { } off) { RewoundPlaylists.SetOn(store, Kind(off), false); Console.WriteLine($"{Kind(off)} is off."); return 0; }
        if (args.Option("--recreate") is { } again)
        {
            RewoundPlaylists.Recreate(store, Kind(again), report.Year);
            Console.WriteLine($"{RewoundPlaylists.Name(Kind(again), report.Year)} will be made again at the next update.");
            return 0;
        }
        if (store.FinalizedReport(report.Year) != null)
        {
            Console.WriteLine($"{report.Year} is finalized, so its playlists are frozen. Nothing to do.");
            return 0;
        }

        bool apply = args.Flag("--apply");
        var plans = RewoundPlaylists.Plan(store, report);
        Console.WriteLine($"Rewound playlists for {report.Year}, from snapshot #{report.Period.EndSnapshotId}:");
        foreach (var p in plans)
        {
            string state = !p.On ? "off" : p.IsStopped ? $"stopped ({p.Row!.Stopped} in iTunes)" : p.IsMade ? "in iTunes" : "not made yet";
            Console.WriteLine($"  {p.Name}: {p.Songs.Count} songs, {state}{(p.NotInITunes.Count > 0 ? $"; {p.NotInITunes.Count} not in iTunes" : "")}");
            if (args.Flag("--songs"))
            {
                foreach (var s in p.Songs) Console.WriteLine($"      {s.Display}");
                foreach (var s in p.NotInITunes) Console.WriteLine($"      (not in iTunes) {s.Display}");
            }
        }
        var work = plans.Where(p => p.On && !p.IsStopped).ToList();
        if (work.Count == 0) { Console.WriteLine("Every playlist is off or stopped."); return 0; }
        if (!ITunesComReader.IsITunesRunning())
        {
            Console.WriteLine("iTunes isn't open, so this is from the Rewind only. Open iTunes and run it again to check each playlist there.");
            return 0;
        }

        Console.WriteLine(apply ? "Changing iTunes..." : "Dry run: nothing will be changed.");
        var write = ITunesRewoundPlaylistWriter.Write(work, RewoundPlaylists.FolderPid(store), apply);
        var now = DateTimeOffset.Now;
        if (apply && write.FolderPid != null) RewoundPlaylists.SetFolderPid(store, write.FolderPid);
        foreach (var r in write.Results)
        {
            string what = r.Outcome switch
            {
                RewoundPlaylistOutcome.Created => r.DryRun ? $"would be made with {r.Added} songs" : $"made with {r.Added} songs",
                RewoundPlaylistOutcome.Updated => $"{(r.DryRun ? "would get" : "got")} {r.Added} new songs, {r.Removed} out",
                RewoundPlaylistOutcome.UpToDate => "already up to date",
                _ => r.Detail ?? r.Outcome.ToString(),
            };
            Console.WriteLine($"  {r.Plan.Name}: {what}{(r.Detail != null && r.Outcome is RewoundPlaylistOutcome.Created ? $" ({r.Detail})" : "")}");
            foreach (var (s, why) in r.Problems) Console.WriteLine($"      ! {s.Display}: {why}");
            RewoundPlaylists.Record(store, r, now);
        }
        RewoundPlaylists.LogProblems(write);
        if (write.MadeFolder) Console.WriteLine("Made a \"Rewound\" playlist folder in iTunes.");
        int problems = write.Results.Count(r => !r.Ok);
        if (apply)
        {
            AppLog.Info($"Rewound playlists {report.Year}: {string.Join(", ", write.Results.GroupBy(r => r.Outcome).Select(g => $"{g.Count()} {g.Key}"))}.");
            Console.WriteLine("Done. Sync your iPhone in iTunes to get them.");
        }
        else Console.WriteLine("Run with --apply to make these changes.");
        return problems > 0 ? 1 : 0;
    }

    static int PutBack(RewoundStore store, Args args)
    {
        bool apply = args.Flag("--apply");
        var dropped = DroppedSongs.Find(store);
        if (dropped.Count == 0) { Console.WriteLine("No songs to put back: no sync took a song you added on your iPhone out of a playlist."); return 0; }
        Console.WriteLine("Songs a sync took out of your playlists:");
        foreach (var d in dropped)
            Console.WriteLine($"  {d.Playlist}: {d.Song.Display} (there {d.LastIn.TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt}, gone by {d.GoneBy.TakenAt.LocalDateTime:MM/dd/yyyy h:mm tt})");
        if (!ITunesComReader.IsITunesRunning())
        {
            Console.WriteLine("iTunes isn't open, so this is from your snapshots only. Open iTunes and run it again to check each song there.");
            return 0;
        }

        Console.WriteLine(apply ? "Adding them in iTunes..." : "Dry run: nothing will be changed.");
        var results = ITunesSongRestorer.Restore(dropped, apply);
        foreach (var r in results)
            Console.WriteLine($"  {r.Song.Playlist}: {r.Song.Song.Display}: " + r.Outcome switch
            {
                RestoreOutcome.Added => "added",
                RestoreOutcome.WouldAdd => "would be added",
                RestoreOutcome.AlreadyThere => "already there",
                _ => $"skipped. {r.Detail}",
            });
        int problems = results.Count(r => !r.Ok);
        if (apply)
        {
            DroppedSongs.Handle(store, results.Where(r => r.IsBack).Select(r => r.Song));
            AppLog.Info($"Put back {results.Count(r => r.Outcome == RestoreOutcome.Added)} songs a sync dropped from playlists; {problems} with problems.");
            Console.WriteLine("Done. Sync your iPhone in iTunes to get them there.");
        }
        else Console.WriteLine("Run with --apply to add them.");
        return problems > 0 ? 1 : 0;
    }

    static string HealthTitle(HealthIssueKind kind) => kind switch
    {
        HealthIssueKind.MissingFile => "Missing files",
        HealthIssueKind.CloudOnly => "Purchases not downloaded",
        HealthIssueKind.DamagedMp3 => "Damaged MP3s",
        HealthIssueKind.PhoneCantPlay => "Songs the phone can't play",
        _ => "Missing details",
    };

    // ------------------------------------------------------------------ migrate

    static int Migrate(RewoundStore store, Args args)
    {
        string from = args.Option("--from") ?? PrototypeImporter.DefaultFolder;
        var importer = new PrototypeImporter(store);
        var plan = importer.Plan(from);
        Console.WriteLine($"MyRewound data in {plan.From} (read only, nothing there is changed):");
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

    static int AllTime(RewoundStore store, Args args)
    {
        var r = new AllTimeBuilder(store).Build(new AllTimeOptions { CountSource = CountSourceSetting(store) });
        string outFile = args.Option("--out") ?? Path.Combine(store.DataFolder, "exports", "Rewind all time.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        File.WriteAllText(outFile, JsonSerializer.Serialize(r, WrappedBuilder.Json), new UTF8Encoding(false));

        Console.WriteLine($"All time{(r.Profile is { } p ? $" for {p}" : "")}, up to {r.UpTo.LocalDateTime:MM/dd/yyyy}:");
        Console.WriteLine($"  {r.Totals.Minutes:N0} minutes ({r.Totals.Hours:N0} hours), {r.Totals.Plays:N0} plays, {r.Totals.Songs:N0} songs, {r.Totals.Artists:N0} artists");
        PrintList("Top songs", r.TopSongs);
        PrintList("Top artists", r.TopArtists);
        foreach (var y in r.Years)
            Console.WriteLine($"  {y.Year}: {y.Minutes:N0} minutes, {y.Plays:N0} plays{(y.FirstYear ? " (only the songs added that year)" : "")}{(y.SoFar ? " so far" : "")}");
        if (r.Finds.Count > 0) Console.WriteLine("  Found each year:");
        foreach (var f in r.Finds)
            Console.WriteLine($"    {f.Year}: {f.NewSongs:N0} songs, {f.NewArtists:N0} artists{(f.BestSong is { } b ? $"; played most: {b.Title} – {b.Subtitle} ({b.Plays:N0})" : "")}");
        foreach (var n in r.Notes) Console.WriteLine($"  * {n}");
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

    static WrappedReport BuildReport(RewoundStore store, Args args, bool includeStreaming = true)
    {
        var snapshots = store.Snapshots();
        if (snapshots.Count == 0) throw new InvalidOperationException("There are no snapshots yet. Run \"rewound snapshot\" or \"rewound migrate\" first.");
        int year = args.Option("--year") is { } y ? int.Parse(y) : snapshots[^1].TakenAt.LocalDateTime.Year;
        long? end = args.Option("--end") is { } e ? long.Parse(e.TrimStart('#')) : null;
        return new WrappedBuilder(store).Build(new WrappedOptions { Year = year, EndSnapshotId = end, CountSource = CountSourceSetting(store), IncludeStreaming = includeStreaming });
    }

    static void PrintSummary(WrappedReport r)
    {
        Console.WriteLine($"Rewind {r.Year}{(r.Profile is { } p ? $" for {p}" : "")}: " +
            (r.Mode == "firstYear" ? "first year (no New Year's snapshot)" : $"{r.Period.From.LocalDateTime:MM/dd/yyyy} to {r.Period.To.LocalDateTime:MM/dd/yyyy}"));
        if (r.Mode == "firstYear")
        {
            Console.WriteLine($"  Songs added this year{string.Concat(r.Streaming.Select(s => $", and {s.Service}"))}: {r.Totals.Minutes:N0} minutes ({r.Totals.Hours:N0} hours), {r.Totals.Plays:N0} plays of {r.Totals.Songs:N0} songs");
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

    // ------------------------------------------------------------------ friends

    static int Streaming(RewoundStore store, Args args)
    {
        string action = args.Next() ?? "status";
        switch (action)
        {
            case "status":
                var services = store.StreamedServices();
                if (services.Count == 0)
                {
                    Console.WriteLine($"No streaming history yet. Get your Spotify data at {StreamingHistory.SpotifyDownloadPage}");
                    Console.WriteLine("(tick \"Extended streaming history\"), then: rewound streaming add <the zip>");
                    return 0;
                }
                foreach (var s in services)
                    Console.WriteLine($"  {s.Service}: {s.Plays:N0} plays, {s.Ms / 60000.0:N0} minutes, {s.First.LocalDateTime:MM/dd/yyyy} to {s.Last.LocalDateTime:MM/dd/yyyy}");
                Console.WriteLine(StreamingHistory.IsOn(store) ? "It counts in your Rewind." : "It's switched off, so it doesn't count in your Rewind (rewound streaming on).");
                return 0;
            case "add":
                string path = args.Next() ?? throw new ArgumentException("Usage: rewound streaming add <zip|folder>");
                var r = StreamingHistory.AddSpotify(store, path);
                Console.WriteLine(r.Added == 0
                    ? "There's nothing new in that download: the extended history you added before covers all of it."
                    : $"Added {r.Plays:N0} {r.Service} plays, {r.From.LocalDateTime:MM/dd/yyyy} to {r.To.LocalDateTime:MM/dd/yyyy} ({(r.Detailed ? "extended history" : "account data")}).");
                return 0;
            case "on" or "off":
                StreamingHistory.SetOn(store, action == "on");
                Console.WriteLine(action == "on" ? "Streaming history counts in your Rewind." : "Your Rewind is about your library only.");
                return 0;
            case "holidays":
                if (args.Next() is { } which)
                {
                    if (which is not ("in" or "out")) return Fail("Usage: rewound streaming holidays [in|out]");
                    StreamingHistory.SetLeaveOutHolidays(store, which == "out");
                }
                var holidays = StreamingHistory.FoundHolidays(store);
                foreach (var (title, artist, count) in holidays) Console.WriteLine($"  {count,3}  {title} – {artist}");
                Console.WriteLine($"{holidays.Sum(x => x.Plays):N0} plays of {holidays.Count:N0} holiday songs you streamed are {(StreamingHistory.LeavesOutHolidays(store) ? "left out of" : "counted in")} your Rewind.");
                return 0;
            case "remove":
                StreamingHistory.Remove(store, StreamingHistory.Spotify);
                Console.WriteLine("Your Spotify history is removed from Rewound.");
                return 0;
            default:
                return Fail($"Unknown streaming action \"{action}\".");
        }
    }

    static int ShareFileCommand(RewoundStore store, Args args)
    {
        var report = BuildReport(store, args);
        string? name = args.Option("--name") ?? ProfileSettings.Name(store);
        if (string.IsNullOrWhiteSpace(name)) return Fail("Say your name: rewound share-file --name <name> (or set it with rewound profile --name).");
        var file = ShareFile.FromReport(report, name, Version);
        string path = args.Option("--out") ?? Path.Combine(store.DataFolder, "exports", file.FileName());
        file.Write(path);
        Console.WriteLine($"Wrote {path}: {file.Name}'s {file.Year}, {file.TopSongs.Count} songs, {file.TopArtists.Count} artists. Send it to a friend.");
        if (file.Note != null) Console.WriteLine(file.Note);
        return 0;
    }

    static int Friends(RewoundStore store, Args args)
    {
        string action = args.Next() ?? "list";
        int? year = args.Option("--year") is { } y ? int.Parse(y) : null;
        switch (action)
        {
            case "list":
                var friends = FriendList.Load(store, year);
                if (friends.Count == 0) { Console.WriteLine("No friends yet: rewound friends add <their .rewound file or Spotify zip>."); return 0; }
                foreach (var f in friends)
                    Console.WriteLine($"  #{f.Id,-3} {f.File.Year}  {f.File.Name,-20} {(f.File.Source == ShareSources.Spotify ? "Spotify" : "Rewound"),-8} " +
                                      $"{f.File.Totals.Minutes,9:N0} minutes  added {f.Row.AddedAt.LocalDateTime:MM/dd/yyyy}");
                return 0;
            case "add":
                string path = args.Next() ?? throw new ArgumentException("Usage: rewound friends add <file|zip|folder> [--name <name>] [--year N]");
                var file = FriendList.Read(path, args.Option("--name"), year, Version);
                bool replacing = FriendList.Has(store, file.Name, file.Year);
                long id = FriendList.Add(store, file);
                Console.WriteLine($"{(replacing ? "Replaced" : "Added")} {file.Name}'s {file.Year} (#{id}, from {(file.Source == ShareSources.Spotify ? "Spotify" : "Rewound")}): " +
                                  $"{file.Totals.Minutes:N0} minutes, {file.Totals.Plays:N0} plays, top artist {file.TopArtists.FirstOrDefault()?.Name ?? "none"}.");
                return 0;
            case "remove":
                if (!long.TryParse(args.Next()?.TrimStart('#'), out long rid)) return Fail("Usage: rewound friends remove <id> (the # from rewound friends).");
                Console.WriteLine(store.RemoveFriend(rid) ? "Removed." : $"There's no friend #{rid}.");
                return 0;
            default:
                return Fail($"Unknown friends action \"{action}\".");
        }
    }

    static int Compare(RewoundStore store, Args args)
    {
        var report = BuildReport(store, args);
        var me = ShareFile.FromReport(report, ProfileSettings.Name(store) ?? "You", Version);
        var friends = FriendList.Load(store, report.Year).Select(f => f.File).ToList();
        if (friends.Count == 0) return Fail($"No friends for {report.Year} yet: rewound friends add <their .rewound file or Spotify zip>.");

        if (args.Option("--with") is { } with)
        {
            var other = friends.FirstOrDefault(f => f.Name.Equals(with, StringComparison.CurrentCultureIgnoreCase))
                        ?? throw new ArgumentException($"No friend called \"{with}\" in {report.Year}.");
            var p = Comparison.Pair(me, other);
            Console.WriteLine($"{p.A} and {p.B}: {p.MatchPercent}% taste match");
            Console.WriteLine($"  Minutes: {p.A} {p.MinutesA:N0}, {p.B} {p.MinutesB:N0}{(p.MoreListening is { } more ? $" ({more} listened more)" : " (about the same)")}");
            Console.WriteLine($"  #1 songs: {p.TopSongA?.Title ?? "none"} / {p.TopSongB?.Title ?? "none"}");
            Console.WriteLine($"  #1 artists: {p.TopArtistA?.Name ?? "none"} / {p.TopArtistB?.Name ?? "none"}");
            Console.WriteLine($"  Shared artists ({p.SharedArtists.Count}): {string.Join(", ", p.SharedArtists.Take(10))}");
            Console.WriteLine($"  Shared songs ({p.SharedSongs.Count}): {string.Join(", ", p.SharedSongs.Take(10).Select(s => s.Title))}");
            return 0;
        }

        var g = Comparison.Group([me, .. friends]);
        Console.WriteLine($"{report.Year}: {g.Tops.Count} people");
        Console.WriteLine("  Minutes: " + string.Join(", ", g.ByMinutes.Select(r => $"{r.Name} {r.Value:N0}")));
        Console.WriteLine("  Songs:   " + string.Join(", ", g.BySongs.Select(r => $"{r.Name} {r.Value:N0}")));
        Console.WriteLine("  Artists: " + string.Join(", ", g.ByArtists.Select(r => $"{r.Name} {r.Value:N0}")));
        if (g.ArtistAnthem is { } aa) Console.WriteLine($"  Group anthem (artist): {aa.Title}, for {string.Join(", ", aa.People)}");
        if (g.SongAnthem is { } sa) Console.WriteLine($"  Group anthem (song): {sa.Title} by {sa.Artist}, for {string.Join(", ", sa.People)}");
        if (g.BestMatch is { } b) Console.WriteLine($"  Best match: {b.A} and {b.B}, {b.Percent}%");
        if (g.MostUnique is { } u) Console.WriteLine($"  Most unique: {u.Name} (average match {u.AverageMatch}%)");
        foreach (var t in g.Tops) Console.WriteLine($"  {t.Name}'s #1: {t.Song?.Title ?? "none"} / {t.Artist?.Name ?? "none"}");
        if (g.SharedFavorites.Count > 0) Console.WriteLine("  Shared favorites: " + string.Join(", ", g.SharedFavorites.Take(10).Select(a => a.Title)));
        Console.WriteLine("  Matches: " + string.Join(", ", g.Matches.Select(m => $"{m.A}–{m.B} {m.Percent}%")));
        foreach (var f in friends.Where(f => f.Note != null)) Console.WriteLine($"  Note for {f.Name}: {f.Note}");
        if (me.Note != null) Console.WriteLine($"  Note for you: {me.Note}");
        return 0;
    }

    static int Profile(RewoundStore store, Args args)
    {
        if (args.Option("--name") is { } name) ProfileSettings.SetName(store, name);
        if (args.Option("--count-source") is { } cs)
        {
            if (cs is not ("max" or "phone" or "itunes")) return Fail("--count-source must be max, phone or itunes.");
            ProfileSettings.SetCountSource(store, cs switch { "phone" => CountSource.PhoneOnly, "itunes" => CountSource.ITunesOnly, _ => CountSource.Max });
        }
        Console.WriteLine($"Name: {ProfileSettings.Name(store) ?? "(not set)"}; counts: {CountSourceSetting(store)}");
        return 0;
    }

    static CountSource CountSourceSetting(RewoundStore store) => ProfileSettings.CountSource(store);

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

    static int PhoneTest(RewoundStore store, Args args)
    {
        string? watch = args.Option("--watch-files");
        string outDir = watch != null ? "" : args.Next() ?? throw new ArgumentException("Usage: rewound phone-test <output folder> | --watch-files <seconds>");
        var device = PhoneLinker.Connected(store).FirstOrDefault()?.Device ?? throw new IOException("No phone connected.");
        using var phone = PhoneConnection.Open(device);
        if (watch != null) return WatchPhone(phone, int.Parse(watch));
        if (args.Option("--copy-file") is { } phonePath)
        {
            // Diagnostic, read only: one file from the phone's media file system into the output folder.
            var bytes = phone.ReadFile(phonePath) ?? throw new IOException($"The phone has no {phonePath}.");
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(Path.Combine(outDir, Path.GetFileName(phonePath)), bytes);
            Console.WriteLine($"Copied {phonePath} ({bytes.Length:N0} bytes) to {outDir}.");
            return 0;
        }
        var files = phone.PullMusicDatabase(new DirectoryInfo(outDir));
        Console.WriteLine($"\"{phone.Name}\" (iOS {phone.IosVersion}): copied {files.Sum(f => f.Length):N0} bytes to {outDir}.");
        return 0;
    }

    /// <summary>
    /// Diagnostic, read only: lists the phone's media file system (the top, and iTunes_Control two levels down) every
    /// two seconds and prints what appeared, went away or changed, to see what an iTunes sync touches.
    /// </summary>
    static int WatchPhone(PhoneConnection phone, int seconds)
    {
        Dictionary<string, string> Scan()
        {
            var state = new Dictionary<string, string>();
            void Walk(string folder, int depth)
            {
                foreach (var name in phone.ListFolder(folder) ?? [])
                {
                    string path = folder == "/" ? "/" + name : folder + "/" + name;
                    if (phone.FileInfo(path) is not { } info) continue;
                    bool isFolder = info.GetValueOrDefault("st_ifmt") == "S_IFDIR";
                    string mtime = long.TryParse(info.GetValueOrDefault("st_mtime"), out var ns)
                        ? DateTimeOffset.FromUnixTimeMilliseconds(ns / 1_000_000).LocalDateTime.ToString("MM/dd/yyyy h:mm:ss tt") : "?";
                    state[path] = isFolder ? $"folder, changed {mtime}" : $"{info.GetValueOrDefault("st_size")} bytes, changed {mtime}";
                    if (isFolder && depth > 0) Walk(path, depth - 1);
                }
            }
            Walk("/", 0);
            Walk("/iTunes_Control", 2);
            return state;
        }

        Console.WriteLine($"Watching \"{phone.Name}\" for {seconds} s, read only. Start a sync in iTunes now.");
        var before = Scan();
        Console.WriteLine($"{DateTime.Now:h:mm:ss tt}  {before.Count} files and folders.");
        var end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            Thread.Sleep(2000);
            var now = Scan();
            string at = DateTime.Now.ToString("h:mm:ss tt");
            foreach (var (path, what) in now)
                if (!before.TryGetValue(path, out var old)) Console.WriteLine($"{at}  + {path}  ({what})");
                else if (old != what) Console.WriteLine($"{at}  ~ {path}  ({what})");
            foreach (var path in before.Keys.Where(p => !now.ContainsKey(p))) Console.WriteLine($"{at}  - {path}");
            before = now;
        }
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
        static readonly HashSet<string> Flags = ["--phone-only", "--itunes-only", "--dry-run", "--wait-phone", "--save", "--new-phone", "--all", "--apply", "--songs"];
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
