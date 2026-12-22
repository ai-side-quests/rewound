using Microsoft.Data.Sqlite;

namespace Rewound.Tests.Fixtures;

/// <summary>
/// Builds a synthetic phone MediaLibrary.sqlitedb shaped like a real one (NOTES §3), ported from
/// reference/test-data/make_fake_phone_db.py. Data is left in the -wal file, as on a real phone.
/// </summary>
public sealed class FakePhoneDb
{
    public sealed record Song(long Pid, string Title, string Artist, string Album, string Genre, int Plays,
        long DurationMs = 200_000, int MediaType = 8, double DateAdded = 0, double DatePurchased = 0, long SyncId = 0,
        int Skips = 0, int Rating = 0, double LastPlayed = 0, string Location = "song.mp3", bool InLibrary = true);

    public sealed record Playlist(long Pid, string Name, long[] Items, int DistinguishedKind = 0, bool Hidden = false,
        bool Folder = false, bool Smart = false);

    public List<Song> Songs { get; } = [];
    public List<Playlist> Playlists { get; } = [];

    /// <summary>"container_item" (current iOS) or "container_items" (older iOS).</summary>
    public string LinkTable { get; init; } = "container_item";
    public bool WithStoreTable { get; init; } = true;

    /// <summary>Seconds since 2001-01-01 UTC, as the phone stores dates.</summary>
    public static double Apple(DateTimeOffset d) => (d - new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds;

    /// <summary>Writes MediaLibrary.sqlitedb, -wal and -shm into <paramref name="folder"/>, copied while the database is open.</summary>
    public string WriteTo(string folder)
    {
        Directory.CreateDirectory(folder);
        var work = Directory.CreateTempSubdirectory("fakephone-");
        var path = Path.Combine(work.FullName, "MediaLibrary.sqlitedb");
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            Exec(db, "PRAGMA journal_mode=WAL");
            Exec(db, "PRAGMA wal_autocheckpoint=0");   // keep the rows in the -wal file
            Exec(db, $"""
                CREATE TABLE item (item_pid INTEGER PRIMARY KEY, media_type INTEGER, item_artist_pid INTEGER, album_pid INTEGER,
                    album_artist_pid INTEGER, genre_id INTEGER, date_added REAL, in_my_library INTEGER);
                CREATE TABLE item_extra (item_pid INTEGER PRIMARY KEY, title TEXT, total_time_ms INTEGER, location TEXT);
                CREATE TABLE item_stats (item_pid INTEGER PRIMARY KEY, play_count_user INTEGER, skip_count_user INTEGER,
                    user_rating INTEGER, date_played REAL);
                CREATE TABLE item_artist (item_artist_pid INTEGER PRIMARY KEY, item_artist TEXT);
                CREATE TABLE album (album_pid INTEGER PRIMARY KEY, album TEXT);
                CREATE TABLE album_artist (album_artist_pid INTEGER PRIMARY KEY, album_artist TEXT);
                CREATE TABLE genre (genre_id INTEGER PRIMARY KEY, genre TEXT);
                CREATE TABLE container (container_pid INTEGER PRIMARY KEY, name TEXT, distinguished_kind INTEGER, is_hidden INTEGER,
                    smart_is_folder INTEGER, smart_criteria BLOB);
                CREATE TABLE {LinkTable} (container_pid INTEGER, item_pid INTEGER, position INTEGER);
                """);
            if (WithStoreTable) Exec(db, "CREATE TABLE item_store (item_pid INTEGER PRIMARY KEY, sync_id INTEGER, date_purchased REAL)");

            var ids = new Dictionary<string, long>();
            long Id(string table, string value)
            {
                var k = table + "\0" + value;
                if (ids.TryGetValue(k, out var id)) return id;
                id = ids.Count + 1;
                ids[k] = id;
                Exec(db, $"INSERT INTO {table} VALUES ($id, $v)", ("$id", id), ("$v", value));
                return id;
            }

            using var tx = db.BeginTransaction();
            foreach (var s in Songs)
            {
                long a = Id("item_artist", s.Artist), al = Id("album", s.Album), aa = Id("album_artist", s.Artist), g = Id("genre", s.Genre);
                Exec(db, "INSERT INTO item VALUES ($p, $mt, $a, $al, $aa, $g, $added, $mine)",
                    ("$p", s.Pid), ("$mt", s.MediaType), ("$a", a), ("$al", al), ("$aa", aa), ("$g", g), ("$added", s.DateAdded), ("$mine", s.InLibrary ? 1 : 0));
                Exec(db, "INSERT INTO item_extra VALUES ($p, $t, $ms, $loc)", ("$p", s.Pid), ("$t", s.Title), ("$ms", s.DurationMs), ("$loc", s.Location));
                Exec(db, "INSERT INTO item_stats VALUES ($p, $plays, $skips, $rating, $lp)",
                    ("$p", s.Pid), ("$plays", s.Plays), ("$skips", s.Skips), ("$rating", s.Rating), ("$lp", s.LastPlayed));
                if (WithStoreTable)
                    Exec(db, "INSERT INTO item_store VALUES ($p, $sync, $bought)", ("$p", s.Pid), ("$sync", s.SyncId), ("$bought", s.DatePurchased));
            }
            foreach (var p in Playlists)
            {
                Exec(db, "INSERT INTO container VALUES ($p, $n, $dk, $h, $f, $sc)",
                    ("$p", p.Pid), ("$n", p.Name), ("$dk", p.DistinguishedKind), ("$h", p.Hidden ? 1 : 0), ("$f", p.Folder ? 1 : 0),
                    ("$sc", p.Smart ? new byte[] { 1, 2, 3 } : null));
                for (int i = 0; i < p.Items.Length; i++)
                    Exec(db, $"INSERT INTO {LinkTable} VALUES ($c, $i, $pos)", ("$c", p.Pid), ("$i", p.Items[i]), ("$pos", i));
            }
            tx.Commit();

            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix))
                    File.Copy(path + suffix, Path.Combine(folder, "MediaLibrary.sqlitedb" + suffix), overwrite: true);
        }
        SqliteConnection.ClearAllPools();
        try { work.Delete(true); } catch (IOException) { }
        return folder;
    }

    static void Exec(SqliteConnection db, string sql, params (string, object?)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }
}
