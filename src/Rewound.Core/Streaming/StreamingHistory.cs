using Rewound.Core.Friends;
using Rewound.Core.Storage;

namespace Rewound.Core.Streaming;

/// <summary>What adding a download did. <see cref="Added"/> is 0 when a fuller history already covers all of it.</summary>
public sealed record StreamingImport(string Service, int Added, int Plays, DateTimeOffset From, DateTimeOffset To, bool Detailed);

/// <summary>
/// The user's own listening on streaming services (SPEC §6), counted with the library's plays: Spotify, from its
/// "Download your data". Every music stream is kept with its time, apart from the library's counts, so it can be
/// switched off or removed. Nothing is fetched from anywhere: the user adds the download.
/// </summary>
public static class StreamingHistory
{
    public const string Spotify = "Spotify";
    /// <summary>Where Spotify makes the download. No country in it: Spotify picks the visitor's.</summary>
    public const string SpotifyDownloadPage = "https://www.spotify.com/account/privacy/";
    const string OnKey = "streaming.on", HolidaysKey = "streaming.holidays", StampKey = "streaming.stamp";

    public static bool IsOn(RewoundStore store) => store.GetSetting(OnKey) != "off";
    public static void SetOn(RewoundStore store, bool on) => store.SetSetting(OnKey, on ? "on" : "off");

    /// <summary>Whether <see cref="HolidaySongs"/> are left out of the streams that count. Off until the user turns it on.</summary>
    public static bool LeavesOutHolidays(RewoundStore store) => store.GetSetting(HolidaysKey) == "out";
    public static void SetLeaveOutHolidays(RewoundStore store, bool leaveOut) => store.SetSetting(HolidaysKey, leaveOut ? "out" : "in");

    /// <summary>Changes whenever the streamed plays a Rewind counts do, so it knows to rebuild.</summary>
    public static string Stamp(RewoundStore store) =>
        IsOn(store) ? $"{store.GetSetting(StampKey)}{(LeavesOutHolidays(store) ? "|no holidays" : "")}" : "off";

    /// <summary>
    /// The streams that count from <paramref name="from"/> up to <paramref name="to"/> (null: no limit), oldest first, and
    /// how many plays of holiday songs were left out, by service. Nothing when streaming is switched off.
    /// </summary>
    public static (List<(string Service, StreamedPlay Play)> Streams, Dictionary<string, int> HolidayPlays) Counted(
        RewoundStore store, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        if (!IsOn(store)) return ([], []);
        var streams = store.StreamedPlays(from, to);
        var left = new Dictionary<string, int>();
        if (LeavesOutHolidays(store))
        {
            var holidays = new HolidaySongs();
            streams.RemoveAll(s =>
            {
                if (!holidays.Is(s.Play)) return false;
                if (s.Play.Counts) left[s.Service] = left.GetValueOrDefault(s.Service) + 1;
                return true;
            });
        }
        return (streams, left);
    }

    /// <summary>The holiday songs found among all streams, most played first, whether or not they're left out now.</summary>
    public static List<(string Title, string Artist, int Plays)> FoundHolidays(RewoundStore store)
    {
        var holidays = new HolidaySongs();
        return [.. store.StreamedPlays(null, null).Where(s => s.Play.Counts && holidays.Is(s.Play))
            .GroupBy(s => (s.Play.Title, s.Play.Artist)).Select(g => (g.Key.Title, g.Key.Artist, g.Count()))
            .OrderByDescending(s => s.Item3).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Adds a Spotify download. It replaces what's there for the time it covers, so adding a newer one, or the same one
    /// again, never counts a play twice. The extended history wins over account data, whichever comes first.
    /// </summary>
    public static StreamingImport AddSpotify(RewoundStore store, string path)
    {
        var (plays, extended) = SpotifyImport.ReadHistory(path);
        if (!plays.Any(p => p.Counts)) throw new InvalidDataException("That Spotify history has no songs played for 30 seconds or more.");
        DateTimeOffset from = plays[0].At, to = plays[^1].At;
        return store.InTransaction(() =>
        {
            // Account data only fills in around a fuller history. Its times are to the minute, rounded down.
            var fuller = extended ? null : store.DetailedStreams(Spotify);
            var add = fuller is { } f ? plays.Where(p => p.At.AddMinutes(1) <= f.From || p.At > f.To).ToList() : plays;
            store.DeleteStreamedPlays(Spotify, extended ? from.AddMinutes(-1) : from, to, onlyUndetailed: !extended);
            store.InsertStreamedPlays(Spotify, add, extended);
            store.SetSetting(StampKey, Guid.NewGuid().ToString("N"));
            return new StreamingImport(Spotify, add.Count, add.Count(p => p.Counts), from, to, extended);
        });
    }

    public static void Remove(RewoundStore store, string service) => store.InTransaction(() =>
    {
        store.DeleteStreamedPlays(service);
        store.SetSetting(StampKey, Guid.NewGuid().ToString("N"));
        return true;
    });
}
