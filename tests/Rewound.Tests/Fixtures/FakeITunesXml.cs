using System.Security;
using System.Text;

namespace Rewound.Tests.Fixtures;

/// <summary>A synthetic "iTunes Music Library.xml", ported from reference/test-data/make_fake_itunes_xml.py.</summary>
public sealed class FakeITunesXml
{
    public sealed record Song(string Pid, string Name, string Artist, string Album, string Genre, int Plays,
        long TotalTimeMs = 200_000, DateTimeOffset? Added = null, DateTimeOffset? LastPlayed = null, string? Location = "file://localhost/D:/Music/x.mp3",
        string? Extra = null);

    public List<Song> Songs { get; } = [];
    public List<(string Name, string[] Pids, string? Extra)> Playlists { get; } = [];

    public string WriteTo(string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("""<!DOCTYPE plist PUBLIC "-//Apple Computer//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">""");
        sb.AppendLine("<plist version=\"1.0\"><dict><key>Major Version</key><integer>1</integer><key>Tracks</key><dict>");
        var trackIds = new Dictionary<string, int>();
        int n = 100;
        foreach (var s in Songs)
        {
            int id = ++n;
            trackIds[s.Pid] = id;
            sb.Append($"<key>{id}</key><dict><key>Track ID</key><integer>{id}</integer>");
            Str(sb, "Name", s.Name); Str(sb, "Artist", s.Artist); Str(sb, "Album", s.Album); Str(sb, "Genre", s.Genre);
            Str(sb, "Kind", "MPEG audio file");
            sb.Append($"<key>Total Time</key><integer>{s.TotalTimeMs}</integer>");
            if (s.Plays > 0) sb.Append($"<key>Play Count</key><integer>{s.Plays}</integer>");
            if (s.Added is { } a) Date(sb, "Date Added", a);
            if (s.LastPlayed is { } lp) Date(sb, "Play Date UTC", lp);
            Str(sb, "Persistent ID", s.Pid);
            if (s.Location != null) Str(sb, "Location", s.Location);
            if (s.Extra != null) sb.Append(s.Extra);
            sb.AppendLine("</dict>");
        }
        sb.AppendLine("</dict><key>Playlists</key><array>");
        sb.Append("<dict><key>Name</key><string>Library</string><key>Master</key><true/><key>Playlist Items</key><array></array></dict>");
        foreach (var (name, pids, extra) in Playlists)
        {
            sb.Append("<dict>");
            Str(sb, "Name", name);
            Str(sb, "Playlist Persistent ID", $"{name.GetHashCode():X8}00000000");
            if (extra != null) sb.Append(extra);
            sb.Append("<key>Playlist Items</key><array>");
            foreach (var p in pids) sb.Append($"<dict><key>Track ID</key><integer>{trackIds[p]}</integer></dict>");
            sb.AppendLine("</array></dict>");
        }
        sb.AppendLine("</array></dict></plist>");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    static void Str(StringBuilder sb, string key, string value) =>
        sb.Append($"<key>{key}</key><string>{SecurityElement.Escape(value)}</string>");

    static void Date(StringBuilder sb, string key, DateTimeOffset d) =>
        sb.Append($"<key>{key}</key><date>{d.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}</date>");
}
