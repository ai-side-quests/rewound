using Microsoft.Data.Sqlite;
using Rewound.Core.Text;

namespace Rewound.Core.Library;

/// <summary>The phone's database doesn't have what Rewound needs (iOS changed it). Carries a friendly message.</summary>
public sealed class PhoneSchemaException(string message) : Exception(message);

/// <summary>
/// Reads songs, play counts and playlists from a copy of the phone's MediaLibrary.sqlitedb (SPEC §5, NOTES §3).
/// Tables and columns are found by introspection, so a missing optional column degrades instead of failing (SPEC §12).
/// </summary>
public static class PhoneLibraryReader
{
    public const int SongMediaType = 8;

    /// <summary>
    /// Reads a pulled database. The folder must hold MediaLibrary.sqlitedb and, if the phone had them, its -wal and -shm
    /// files. They are copied to a scratch folder first: SQLite folds the -wal in on open, which needs to write.
    /// </summary>
    public static LibraryRead Read(string pullFolder, DateTimeOffset readAt)
    {
        var scratch = Directory.CreateTempSubdirectory("rewound-phone-");
        try
        {
            foreach (var f in Directory.GetFiles(pullFolder, "MediaLibrary.sqlitedb*"))
                File.Copy(f, Path.Combine(scratch.FullName, Path.GetFileName(f)));
            var db = Path.Combine(scratch.FullName, "MediaLibrary.sqlitedb");
            if (!File.Exists(db)) throw new FileNotFoundException("No MediaLibrary.sqlitedb in the pull folder.", db);

            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
            conn.Open();
            var (tracks, playlists) = ReadOpen(conn);
            return new LibraryRead(LibrarySource.Phone, readAt, tracks, playlists, pullFolder);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { scratch.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        }
    }

    internal static (List<LibraryTrack>, List<LibraryPlaylist>) ReadOpen(SqliteConnection conn)
    {
        var schema = Schema.Load(conn);
        var tracks = ReadTracks(conn, schema);
        var playlists = ReadPlaylists(conn, schema, tracks.Select(t => t.PhonePid!).ToHashSet());
        return (tracks, playlists);
    }

    static List<LibraryTrack> ReadTracks(SqliteConnection conn, Schema s)
    {
        if (!s.Has("item", "item_pid"))
            throw new PhoneSchemaException("The phone's music database has an unexpected layout (no songs table).");
        if (!s.Has("item_extra", "title"))
            throw new PhoneSchemaException("The phone's music database has an unexpected layout (no song titles).");
        if (!s.Has("item_stats", "play_count_user"))
            throw new PhoneSchemaException("The phone's music database has an unexpected layout (no play counts).");

        var select = new List<string> { "i.item_pid AS pid" };
        var joins = new List<string>
        {
            "LEFT JOIN item_extra x ON x.item_pid = i.item_pid",
            "LEFT JOIN item_stats st ON st.item_pid = i.item_pid",
        };

        void Col(string alias, string table, string column, string name, string fallback = "NULL") =>
            select.Add(s.Has(table, column) ? $"{alias}.{column} AS {name}" : $"{fallback} AS {name}");

        void Lookup(string alias, string table, string key, string value, string name)
        {
            if (s.Has(table, key) && s.Has(table, value) && s.Has("item", key))
            {
                joins.Add($"LEFT JOIN {table} {alias} ON {alias}.{key} = i.{key}");
                select.Add($"{alias}.{value} AS {name}");
            }
            else select.Add($"'' AS {name}");
        }

        Col("x", "item_extra", "title", "title");
        Col("x", "item_extra", "total_time_ms", "ms", "0");
        Col("x", "item_extra", "location", "location", "''");
        Col("st", "item_stats", "play_count_user", "plays", "0");
        Col("st", "item_stats", "skip_count_user", "skips");
        Col("st", "item_stats", "user_rating", "rating");
        Col("st", "item_stats", "date_played", "last_played");
        Col("i", "item", "media_type", "media_type");
        Col("i", "item", "date_added", "date_added");
        Col("i", "item", "in_my_library", "in_library");
        Lookup("ar", "item_artist", "item_artist_pid", "item_artist", "artist");
        Lookup("al", "album", "album_pid", "album", "album");
        Lookup("aa", "album_artist", "album_artist_pid", "album_artist", "album_artist");
        Lookup("g", "genre", "genre_id", "genre", "genre");

        if (s.Has("item_store", "item_pid"))
        {
            joins.Add("LEFT JOIN item_store so ON so.item_pid = i.item_pid");
            Col("so", "item_store", "sync_id", "sync_id");
            Col("so", "item_store", "date_purchased", "date_purchased");
        }
        else select.AddRange(["NULL AS sync_id", "NULL AS date_purchased"]);

        if (s.Has("item_state", "item_pid") && s.Has("item_state", "is_placeholder"))
        {
            joins.Add("LEFT JOIN item_state sa ON sa.item_pid = i.item_pid");
            select.Add("sa.is_placeholder AS placeholder");
        }
        else select.Add("NULL AS placeholder");

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", select)} FROM item i {string.Join(" ", joins)}";

        var rows = new List<(long mediaType, LibraryTrack track)>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                string title = Str(r, "title");
                if (title.Length == 0) continue;
                long syncId = Long(r, "sync_id") ?? 0;
                int plays = (int)Math.Clamp(Long(r, "plays") ?? 0, 0, int.MaxValue);
                // The phone also keeps songs that aren't in the library, such as ones rated in Apple Music long ago
                // (NOTES §3). They come and go by themselves; without plays there's nothing to count.
                if (Long(r, "in_library") == 0 && plays == 0) continue;
                string location = Str(r, "location");
                bool placeholder = (Long(r, "placeholder") ?? 0) != 0;
                rows.Add((Long(r, "media_type") ?? -1, new LibraryTrack
                {
                    Source = LibrarySource.Phone,
                    PhonePid = AppleTime.Hex(r.GetInt64(r.GetOrdinal("pid"))),
                    ITunesPid = syncId != 0 ? AppleTime.Hex(syncId) : null,
                    Title = title,
                    Artist = Str(r, "artist"),
                    Album = Str(r, "album"),
                    AlbumArtist = Str(r, "album_artist"),
                    Genre = Str(r, "genre"),
                    DurationMs = Long(r, "ms") ?? 0,
                    Plays = plays,
                    Skips = Long(r, "skips") is { } sk ? (int)Math.Clamp(sk, 0, int.MaxValue) : null,
                    Rating = Long(r, "rating") is { } rt ? (int)Math.Clamp(rt, 0, 100) : null,
                    LastPlayed = AppleTime.FromPhone(Double(r, "last_played")),
                    DateAdded = AppleTime.FromPhone(Double(r, "date_added")),
                    DatePurchased = AppleTime.FromPhone(Double(r, "date_purchased")),
                    HasLocalFile = location.Length > 0 && !placeholder,
                }));
            }
        }

        // media_type 8 = songs on recent iOS. If no row uses 8 (an older or changed schema), keep everything.
        bool hasSongs = rows.Any(x => x.mediaType == SongMediaType);
        return rows.Where(x => !hasSongs || x.mediaType == SongMediaType).Select(x => x.track).ToList();
    }

    static List<LibraryPlaylist> ReadPlaylists(SqliteConnection conn, Schema s, HashSet<string> songPids)
    {
        // "container_item" on current iOS, "container_items" on older versions (NOTES §3).
        string? link = new[] { "container_item", "container_items" }.FirstOrDefault(t => s.Has(t, "item_pid") && s.Has(t, "container_pid"));
        if (link is null || !s.Has("container", "container_pid") || !s.Has("container", "name")) return [];

        var where = new List<string> { "c.name IS NOT NULL", "c.name <> ''" };
        if (s.Has("container", "distinguished_kind")) where.Add("COALESCE(c.distinguished_kind, 0) = 0");
        if (s.Has("container", "is_hidden")) where.Add("COALESCE(c.is_hidden, 0) = 0");
        if (s.Has("container", "smart_is_folder")) where.Add("COALESCE(c.smart_is_folder, 0) = 0");
        if (s.Has("container", "smart_criteria")) where.Add("(c.smart_criteria IS NULL OR length(c.smart_criteria) = 0)");
        string order = s.Has(link, "position") ? "position" : "ROWID";

        var containers = new List<(long pid, string name)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT c.container_pid, c.name FROM container c WHERE {string.Join(" AND ", where)} ORDER BY c.name";
            using var r = cmd.ExecuteReader();
            while (r.Read()) containers.Add((r.GetInt64(0), r.GetString(1)));
        }

        var result = new List<LibraryPlaylist>();
        foreach (var (pid, name) in containers)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT item_pid FROM {link} WHERE container_pid = $c ORDER BY {order}";
            cmd.Parameters.AddWithValue("$c", pid);
            var items = new List<string>();
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                {
                    var hex = AppleTime.Hex(r.GetInt64(0));
                    if (songPids.Contains(hex)) items.Add(hex);
                }
            if (items.Count > 0) result.Add(new LibraryPlaylist(name, AppleTime.Hex(pid), items));
        }
        return result;
    }

    static string Str(SqliteDataReader r, string name)
    {
        int i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i))?.Trim() ?? "";
    }

    static long? Long(SqliteDataReader r, string name)
    {
        int i = r.GetOrdinal(name);
        if (r.IsDBNull(i)) return null;
        var v = r.GetValue(i);
        return v switch { long l => l, double d => (long)d, string str when long.TryParse(str, out var p) => p, _ => null };
    }

    static double? Double(SqliteDataReader r, string name)
    {
        int i = r.GetOrdinal(name);
        if (r.IsDBNull(i)) return null;
        var v = r.GetValue(i);
        return v switch { long l => l, double d => d, string str when double.TryParse(str, System.Globalization.CultureInfo.InvariantCulture, out var p) => p, _ => null };
    }

    /// <summary>Table and column names, from sqlite_master and PRAGMA table_info.</summary>
    internal sealed class Schema
    {
        public Dictionary<string, HashSet<string>> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Has(string table, string column) => Tables.TryGetValue(table, out var c) && c.Contains(column);

        public static Schema Load(SqliteConnection conn)
        {
            var s = new Schema();
            var names = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
                using var r = cmd.ExecuteReader();
                while (r.Read()) names.Add(r.GetString(0));
            }
            foreach (var t in names)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"PRAGMA table_info(\"{t.Replace("\"", "\"\"")}\")";
                var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var r = cmd.ExecuteReader();
                while (r.Read()) cols.Add(r.GetString(1));
                s.Tables[t] = cols;
            }
            return s;
        }
    }
}
