using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rewound.Core.Streaming;
using Rewound.Core.Text;

namespace Rewound.Core.Storage;

/// <summary>
/// The profile's SQLite database, <c>rewound.db</c> in the data folder (SPEC §4). One connection, used from one thread.
/// </summary>
public sealed class RewoundStore : IDisposable
{
    public const string FileName = "rewound.db";
    const int SchemaVersion = 6;

    readonly SqliteConnection _conn;
    SqliteTransaction? _tx;

    public string DataFolder { get; }
    public string DatabasePath => Path.Combine(DataFolder, FileName);

    RewoundStore(string dataFolder, SqliteConnection conn)
    {
        DataFolder = dataFolder;
        _conn = conn;
    }

    public static RewoundStore Open(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        var path = Path.Combine(dataFolder, FileName);
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false,
        }.ToString());
        conn.Open();
        var store = new RewoundStore(Path.GetFullPath(dataFolder), conn);
        store.Exec("PRAGMA journal_mode = WAL");
        store.Migrate();
        store.RenameLegacyFolders();
        return store;
    }

    void Migrate()
    {
        long version = Scalar<long>("PRAGMA user_version");
        if (version > SchemaVersion)
            throw new InvalidOperationException("This data folder was made by a newer version of Rewound. Update Rewound first.");
        if (version == SchemaVersion) return;

        using var tx = _conn.BeginTransaction();
        _tx = tx;
        if (version < 1) CreateTables();
        if (version < 2) RenameLegacyLabels();
        if (version < 3) CreateRewoundPlaylistTable();
        if (version < 4) CreateFriendTable();
        if (version < 5) AddPhoneLinked();
        if (version < 6) CreateStreamedPlayTable();
        Exec($"PRAGMA user_version = {SchemaVersion}");
        tx.Commit();
        _tx = null;
    }

    void CreateTables() => Exec("""
            CREATE TABLE device(
                id INTEGER PRIMARY KEY, udid TEXT UNIQUE, name TEXT NOT NULL, linked_at TEXT NOT NULL, retired_at TEXT);
            CREATE TABLE track(
                id INTEGER PRIMARY KEY, key TEXT NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL, album TEXT NOT NULL,
                album_artist TEXT NOT NULL, genre TEXT NOT NULL, duration_ms INTEGER NOT NULL,
                date_added TEXT, date_purchased TEXT, phone_pid TEXT, itunes_pid TEXT, first_seen TEXT NOT NULL);
            CREATE INDEX track_key ON track(key);
            CREATE INDEX track_phone_pid ON track(phone_pid);
            CREATE INDEX track_itunes_pid ON track(itunes_pid);
            CREATE TABLE snapshot(
                id INTEGER PRIMARY KEY, taken_at TEXT NOT NULL,
                source TEXT NOT NULL CHECK (source IN ('phone','itunes','both','import')),
                device_id INTEGER REFERENCES device(id),
                kind TEXT NOT NULL CHECK (kind IN ('auto','manual','start_of_year','year_end','migration')),
                note TEXT);
            CREATE INDEX snapshot_taken_at ON snapshot(taken_at);
            CREATE TABLE observation(
                snapshot_id INTEGER NOT NULL REFERENCES snapshot(id) ON DELETE CASCADE,
                track_id INTEGER NOT NULL REFERENCES track(id),
                phone_plays INTEGER, phone_skips INTEGER, itunes_plays INTEGER, last_played TEXT, rating INTEGER,
                PRIMARY KEY (snapshot_id, track_id)) WITHOUT ROWID;
            CREATE INDEX observation_track ON observation(track_id);
            CREATE TABLE reset_event(
                id INTEGER PRIMARY KEY, device_id INTEGER REFERENCES device(id), detected_at TEXT NOT NULL,
                snapshot_id INTEGER REFERENCES snapshot(id) ON DELETE CASCADE, reason TEXT NOT NULL);
            CREATE TABLE playlist_state(
                id INTEGER PRIMARY KEY, name TEXT NOT NULL, side TEXT NOT NULL, taken_at TEXT NOT NULL, track_keys_json TEXT NOT NULL);
            CREATE TABLE playlist_seen(
                snapshot_id INTEGER NOT NULL REFERENCES snapshot(id) ON DELETE CASCADE, side TEXT NOT NULL, name TEXT NOT NULL,
                track_ids_json TEXT NOT NULL, PRIMARY KEY (snapshot_id, side, name));
            CREATE TABLE exclusion(
                kind TEXT NOT NULL CHECK (kind IN ('playlist','artist','track')), value TEXT NOT NULL, PRIMARY KEY (kind, value));
            CREATE TABLE setting(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE report(
                year INTEGER NOT NULL, generated_at TEXT NOT NULL, finalized INTEGER NOT NULL DEFAULT 0, json TEXT NOT NULL,
                PRIMARY KEY (year, generated_at));
            """);

    // Version 3: the iTunes playlists Rewound made and keeps up to date (SPEC §7), one per kind and year.
    void CreateRewoundPlaylistTable() => Exec("""
            CREATE TABLE IF NOT EXISTS rewound_playlist(
                kind TEXT NOT NULL, year INTEGER NOT NULL, name TEXT NOT NULL, itunes_pid TEXT, updated_at TEXT,
                track_ids_json TEXT NOT NULL DEFAULT '[]', stopped TEXT, PRIMARY KEY (kind, year));
            """);

    // Version 4: friends' years to compare with (SPEC §8): share files and Spotify imports, one per name and year.
    void CreateFriendTable() => Exec("""
            CREATE TABLE IF NOT EXISTS friend(
                id INTEGER PRIMARY KEY, name TEXT NOT NULL COLLATE NOCASE, year INTEGER NOT NULL, source TEXT NOT NULL,
                added_at TEXT NOT NULL, share_json TEXT NOT NULL, UNIQUE(name, year));
            """);

    // Version 5: whether each phone song was linked to its iTunes one, to tell the songs a sync takes out of a playlist
    // from the ones the user took out (SPEC §9). Earlier snapshots don't say.
    void AddPhoneLinked()
    {
        if (Scalar<long>("SELECT COUNT(*) FROM pragma_table_info('observation') WHERE name = 'phone_linked'") == 0)
            Exec("ALTER TABLE observation ADD COLUMN phone_linked INTEGER");
    }

    // Version 6: the user's own plays on streaming services (SPEC §6), one row per stream. "detailed": from a full history.
    void CreateStreamedPlayTable() => Exec("""
            CREATE TABLE IF NOT EXISTS streamed_play(
                id INTEGER PRIMARY KEY, service TEXT NOT NULL, at TEXT NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL,
                album TEXT, ms INTEGER NOT NULL, detailed INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS streamed_play_at ON streamed_play(at);
            """);

    // The prototype was first called MyWrapped, then MyRewound. Version 2 renames the labels an import saved under
    // the old name. (The "migrated_from" setting is a real folder path, so it stays as it is.)
    void RenameLegacyLabels() => Exec("""
            UPDATE device SET name = 'iPhone (imported from MyRewound)' WHERE name = 'iPhone (imported from MyWrapped)';
            UPDATE snapshot SET note = replace(note, 'Imported from MyWrapped', 'Imported from MyRewound')
                WHERE note LIKE 'Imported from MyWrapped%';
            """);

    /// <summary>
    /// Moves the copies of the prototype's reports from imported\MyWrapped to imported\MyRewound. These are Rewound's
    /// own copies in its data folder; the prototype's folder isn't touched. Left as they are if both folders exist.
    /// </summary>
    void RenameLegacyFolders()
    {
        string imported = Path.Combine(DataFolder, "imported");
        string legacy = Path.Combine(imported, "MyWrapped"), current = Path.Combine(imported, "MyRewound");
        if (!Directory.Exists(legacy) || Directory.Exists(current)) return;
        try { Directory.Move(legacy, current); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // tried again next time
    }

    // ------------------------------------------------------------------ transactions

    /// <summary>Runs <paramref name="work"/> in one transaction: all of it is saved, or none of it.</summary>
    public T InTransaction<T>(Func<T> work)
    {
        if (_tx != null) return work();
        using var tx = _conn.BeginTransaction();
        _tx = tx;
        try
        {
            var result = work();
            tx.Commit();
            return result;
        }
        finally { _tx = null; }
    }

    // ------------------------------------------------------------------ settings

    public string? GetSetting(string key) =>
        Query("SELECT value FROM setting WHERE key = $k", r => r.IsDBNull(0) ? null : r.GetString(0), ("$k", key)).FirstOrDefault();

    public void SetSetting(string key, string? value) =>
        Exec("INSERT INTO setting(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value));

    // ------------------------------------------------------------------ devices

    public List<DeviceRow> Devices() =>
        Query("SELECT id, udid, name, linked_at, retired_at FROM device ORDER BY id", ReadDevice);

    public DeviceRow? DeviceByUdid(string udid) =>
        Query("SELECT id, udid, name, linked_at, retired_at FROM device WHERE udid = $u", ReadDevice, ("$u", udid)).FirstOrDefault();

    public DeviceRow AddDevice(string? udid, string name, DateTimeOffset linkedAt)
    {
        Exec("INSERT INTO device(udid, name, linked_at) VALUES ($u, $n, $l)", ("$u", udid), ("$n", name), ("$l", AppleTime.ToDb(linkedAt)));
        return new DeviceRow(LastId(), udid, name, linkedAt, null);
    }

    public void UpdateDevice(long id, string? udid, string name) =>
        Exec("UPDATE device SET udid = $u, name = $n WHERE id = $id", ("$u", udid), ("$n", name), ("$id", id));

    public void RetireDevice(long id, DateTimeOffset at) =>
        Exec("UPDATE device SET retired_at = $r WHERE id = $id", ("$r", AppleTime.ToDb(at)), ("$id", id));

    static DeviceRow ReadDevice(SqliteDataReader r) => new(
        r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2),
        AppleTime.FromDb(r.GetValue(3))!.Value, AppleTime.FromDb(r.GetValue(4)));

    // ------------------------------------------------------------------ tracks

    public List<TrackRow> Tracks() => Query("""
        SELECT id, key, title, artist, album, album_artist, genre, duration_ms, date_added, date_purchased, phone_pid, itunes_pid, first_seen
        FROM track ORDER BY id
        """, r => new TrackRow
    {
        Id = r.GetInt64(0), Key = r.GetString(1), Title = r.GetString(2), Artist = r.GetString(3), Album = r.GetString(4),
        AlbumArtist = r.GetString(5), Genre = r.GetString(6), DurationMs = r.GetInt64(7),
        DateAdded = AppleTime.FromDb(r.GetValue(8)), DatePurchased = AppleTime.FromDb(r.GetValue(9)),
        PhonePid = r.IsDBNull(10) ? null : r.GetString(10), ITunesPid = r.IsDBNull(11) ? null : r.GetString(11),
        FirstSeen = AppleTime.FromDb(r.GetValue(12))!.Value,
    });

    public void InsertTrack(TrackRow t)
    {
        Exec("""
            INSERT INTO track(key, title, artist, album, album_artist, genre, duration_ms, date_added, date_purchased, phone_pid, itunes_pid, first_seen)
            VALUES ($key, $title, $artist, $album, $aa, $genre, $ms, $added, $bought, $ppid, $ipid, $first)
            """, TrackParams(t));
        t.Id = LastId();
    }

    public void UpdateTrack(TrackRow t) => Exec("""
        UPDATE track SET key = $key, title = $title, artist = $artist, album = $album, album_artist = $aa, genre = $genre,
            duration_ms = $ms, date_added = $added, date_purchased = $bought, phone_pid = $ppid, itunes_pid = $ipid, first_seen = $first
        WHERE id = $id
        """, [.. TrackParams(t), ("$id", t.Id)]);

    static (string, object?)[] TrackParams(TrackRow t) =>
    [
        ("$key", t.Key), ("$title", t.Title), ("$artist", t.Artist), ("$album", t.Album), ("$aa", t.AlbumArtist), ("$genre", t.Genre),
        ("$ms", t.DurationMs), ("$added", AppleTime.ToDb(t.DateAdded)), ("$bought", AppleTime.ToDb(t.DatePurchased)),
        ("$ppid", t.PhonePid), ("$ipid", t.ITunesPid), ("$first", AppleTime.ToDb(t.FirstSeen)),
    ];

    // ------------------------------------------------------------------ snapshots

    public List<SnapshotRow> Snapshots() =>
        Query("SELECT id, taken_at, source, device_id, kind, note FROM snapshot ORDER BY taken_at, id", r => new SnapshotRow(
            r.GetInt64(0), AppleTime.FromDb(r.GetValue(1))!.Value, r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3),
            r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));

    public SnapshotRow InsertSnapshot(DateTimeOffset takenAt, string source, long? deviceId, string kind, string? note)
    {
        Exec("INSERT INTO snapshot(taken_at, source, device_id, kind, note) VALUES ($t, $s, $d, $k, $n)",
            ("$t", AppleTime.ToDb(takenAt)), ("$s", source), ("$d", deviceId), ("$k", kind), ("$n", note));
        return new SnapshotRow(LastId(), takenAt, source, deviceId, kind, note);
    }

    public void SetSnapshotKind(long id, string kind) => Exec("UPDATE snapshot SET kind = $k WHERE id = $id", ("$k", kind), ("$id", id));

    public void DeleteSnapshot(long id) => Exec("DELETE FROM snapshot WHERE id = $id", ("$id", id));

    public void InsertObservations(IEnumerable<ObservationRow> rows)
    {
        using var cmd = Command("""
            INSERT INTO observation(snapshot_id, track_id, phone_plays, phone_skips, itunes_plays, last_played, rating, phone_linked)
            VALUES ($s, $t, $pp, $ps, $ip, $lp, $r, $pl)
            """);
        var p = new[] { "$s", "$t", "$pp", "$ps", "$ip", "$lp", "$r", "$pl" }.Select(n => cmd.Parameters.Add(new SqliteParameter(n, null))).ToArray();
        foreach (var o in rows)
        {
            p[0].Value = o.SnapshotId; p[1].Value = o.TrackId;
            p[2].Value = (object?)o.PhonePlays ?? DBNull.Value; p[3].Value = (object?)o.PhoneSkips ?? DBNull.Value;
            p[4].Value = (object?)o.ITunesPlays ?? DBNull.Value; p[5].Value = (object?)AppleTime.ToDb(o.LastPlayed) ?? DBNull.Value;
            p[6].Value = (object?)o.Rating ?? DBNull.Value;
            p[7].Value = o.PhoneLinked is { } linked ? (linked ? 1 : 0) : DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>How many songs each snapshot recorded, and how many had been played, by snapshot id.</summary>
    public Dictionary<long, (int Songs, int Played)> SnapshotSizes() => Query(
        "SELECT snapshot_id, COUNT(*), SUM(MAX(COALESCE(phone_plays, 0), COALESCE(itunes_plays, 0)) > 0) FROM observation GROUP BY snapshot_id",
        r => (Id: r.GetInt64(0), Songs: r.GetInt32(1), Played: r.IsDBNull(2) ? 0 : r.GetInt32(2)))
        .ToDictionary(x => x.Id, x => (x.Songs, x.Played));

    public List<ObservationRow> Observations(long? snapshotId = null) => Query(
        "SELECT snapshot_id, track_id, phone_plays, phone_skips, itunes_plays, last_played, rating, phone_linked FROM observation"
        + (snapshotId is null ? "" : " WHERE snapshot_id = $s"),
        r => new ObservationRow(r.GetInt64(0), r.GetInt64(1),
            r.IsDBNull(2) ? null : r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.IsDBNull(4) ? null : r.GetInt32(4),
            AppleTime.FromDb(r.GetValue(5)), r.IsDBNull(6) ? null : r.GetInt32(6),
            r.IsDBNull(7) ? null : r.GetInt32(7) != 0),
        snapshotId is null ? [] : [("$s", snapshotId)]);

    // ------------------------------------------------------------------ resets

    public void InsertResetEvent(long? deviceId, DateTimeOffset at, long? snapshotId, string reason) =>
        Exec("INSERT INTO reset_event(device_id, detected_at, snapshot_id, reason) VALUES ($d, $a, $s, $r)",
            ("$d", deviceId), ("$a", AppleTime.ToDb(at)), ("$s", snapshotId), ("$r", reason));

    public List<ResetEventRow> ResetEvents() =>
        Query("SELECT id, device_id, detected_at, snapshot_id, reason FROM reset_event ORDER BY detected_at", r => new ResetEventRow(
            r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), AppleTime.FromDb(r.GetValue(2))!.Value,
            r.IsDBNull(3) ? null : r.GetInt64(3), r.GetString(4)));

    // ------------------------------------------------------------------ streamed plays

    public void InsertStreamedPlays(string service, IEnumerable<StreamedPlay> plays, bool detailed)
    {
        using var cmd = Command("INSERT INTO streamed_play(service, at, title, artist, album, ms, detailed) VALUES ($s, $a, $t, $r, $l, $m, $d)");
        var p = new[] { "$s", "$a", "$t", "$r", "$l", "$m", "$d" }.Select(n => cmd.Parameters.Add(new SqliteParameter(n, null))).ToArray();
        p[0].Value = service;
        p[6].Value = detailed ? 1 : 0;
        foreach (var x in plays)
        {
            p[1].Value = AppleTime.ToDb(x.At); p[2].Value = x.Title; p[3].Value = x.Artist;
            p[4].Value = (object?)x.Album ?? DBNull.Value; p[5].Value = x.Ms;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Forgets a service's plays in a stretch of time (both ends included), or only the ones that aren't detailed.</summary>
    public void DeleteStreamedPlays(string service, DateTimeOffset from, DateTimeOffset to, bool onlyUndetailed) => Exec(
        "DELETE FROM streamed_play WHERE service = $s AND at >= $f AND at <= $t" + (onlyUndetailed ? " AND detailed = 0" : ""),
        ("$s", service), ("$f", AppleTime.ToDb(from)), ("$t", AppleTime.ToDb(to)));

    public void DeleteStreamedPlays(string service) => Exec("DELETE FROM streamed_play WHERE service = $s", ("$s", service));

    /// <summary>Every stream from <paramref name="from"/> up to, not including, <paramref name="to"/> (null: no limit), oldest first.</summary>
    public List<(string Service, StreamedPlay Play)> StreamedPlays(DateTimeOffset? from, DateTimeOffset? to) => Query(
        "SELECT service, at, title, artist, album, ms FROM streamed_play WHERE at >= $f AND at < $t ORDER BY at, id",
        r => (r.GetString(0), new StreamedPlay(AppleTime.FromDb(r.GetValue(1))!.Value, r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5))),
        ("$f", from is { } f ? AppleTime.ToDb(f) : ""), ("$t", to is { } t ? AppleTime.ToDb(t) : "9999"));

    public List<StreamedServiceRow> StreamedServices() => Query(
        "SELECT service, SUM(ms >= $min), SUM(ms), MIN(at), MAX(at), MIN(detailed) FROM streamed_play GROUP BY service ORDER BY service",
        r => new StreamedServiceRow(r.GetString(0), r.GetInt32(1), r.GetInt64(2), AppleTime.FromDb(r.GetValue(3))!.Value,
            AppleTime.FromDb(r.GetValue(4))!.Value, r.GetInt32(5) != 0),
        ("$min", StreamedPlay.MinMs));

    /// <summary>The stretch of time a service's detailed history covers, if there is one.</summary>
    public (DateTimeOffset From, DateTimeOffset To)? DetailedStreams(string service) => Query(
        "SELECT MIN(at), MAX(at) FROM streamed_play WHERE service = $s AND detailed = 1",
        r => r.IsDBNull(0) ? ((DateTimeOffset, DateTimeOffset)?)null : (AppleTime.FromDb(r.GetValue(0))!.Value, AppleTime.FromDb(r.GetValue(1))!.Value),
        ("$s", service))[0];

    // ------------------------------------------------------------------ playlists seen

    public void InsertPlaylistSeen(PlaylistSeenRow row) =>
        Exec("INSERT OR REPLACE INTO playlist_seen(snapshot_id, side, name, track_ids_json) VALUES ($s, $side, $n, $j)",
            ("$s", row.SnapshotId), ("$side", row.Side), ("$n", row.Name), ("$j", JsonSerializer.Serialize(row.TrackIds)));

    /// <summary>Every playlist's members in every snapshot.</summary>
    public List<PlaylistSeenRow> PlaylistHistory() => Query(
        "SELECT snapshot_id, side, name, track_ids_json FROM playlist_seen",
        r => new PlaylistSeenRow(r.GetInt64(0), r.GetString(1), r.GetString(2),
            JsonSerializer.Deserialize<List<long>>(r.GetString(3)) ?? []));

    /// <summary>The most recent membership of each playlist name on each side.</summary>
    public List<PlaylistSeenRow> LatestPlaylists() => Query("""
        SELECT p.snapshot_id, p.side, p.name, p.track_ids_json FROM playlist_seen p
        JOIN snapshot s ON s.id = p.snapshot_id
        WHERE s.taken_at = (SELECT MAX(s2.taken_at) FROM playlist_seen p2 JOIN snapshot s2 ON s2.id = p2.snapshot_id
                            WHERE p2.side = p.side AND p2.name = p.name)
        """, r => new PlaylistSeenRow(r.GetInt64(0), r.GetString(1), r.GetString(2),
            JsonSerializer.Deserialize<List<long>>(r.GetString(3)) ?? []));

    // ------------------------------------------------------------------ Rewound playlists

    public List<RewoundPlaylistRow> RewoundPlaylists() => Query(
        "SELECT kind, year, name, itunes_pid, updated_at, track_ids_json, stopped FROM rewound_playlist ORDER BY year, kind",
        r => new RewoundPlaylistRow(r.GetString(0), r.GetInt32(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
            AppleTime.FromDb(r.GetValue(4)), JsonSerializer.Deserialize<List<long>>(r.GetString(5)) ?? [], r.IsDBNull(6) ? null : r.GetString(6)));

    public void SaveRewoundPlaylist(RewoundPlaylistRow row) => Exec("""
        INSERT OR REPLACE INTO rewound_playlist(kind, year, name, itunes_pid, updated_at, track_ids_json, stopped)
        VALUES ($k, $y, $n, $p, $u, $j, $s)
        """, ("$k", row.Kind), ("$y", row.Year), ("$n", row.Name), ("$p", row.ITunesPid), ("$u", AppleTime.ToDb(row.UpdatedAt)),
        ("$j", JsonSerializer.Serialize(row.TrackIds)), ("$s", row.Stopped));

    /// <summary>Forgets a playlist, so the next update creates it again.</summary>
    public void ForgetRewoundPlaylist(string kind, int year) =>
        Exec("DELETE FROM rewound_playlist WHERE kind = $k AND year = $y", ("$k", kind), ("$y", year));

    // ------------------------------------------------------------------ friends

    /// <summary>Friends' years, by year then name (all years when <paramref name="year"/> is null).</summary>
    public List<FriendRow> Friends(int? year = null) => Query(
        "SELECT id, name, year, source, added_at, share_json FROM friend WHERE $y IS NULL OR year = $y ORDER BY year, name",
        r => new FriendRow(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetString(3), AppleTime.FromDb(r.GetValue(4)) ?? default, r.GetString(5)),
        ("$y", year));

    /// <summary>Adds a friend's year, or replaces the one with the same name and year. Returns its id.</summary>
    public long SaveFriend(string name, int year, string source, string shareJson)
    {
        Exec("""
            INSERT INTO friend(name, year, source, added_at, share_json) VALUES ($n, $y, $s, $a, $j)
            ON CONFLICT(name, year) DO UPDATE SET source = excluded.source, added_at = excluded.added_at, share_json = excluded.share_json
            """, ("$n", name), ("$y", year), ("$s", source), ("$a", AppleTime.ToDb(DateTimeOffset.Now)), ("$j", shareJson));
        return Query("SELECT id FROM friend WHERE name = $n AND year = $y", r => r.GetInt64(0), ("$n", name), ("$y", year))[0];
    }

    public bool RemoveFriend(long id) => Exec("DELETE FROM friend WHERE id = $i", ("$i", id)) > 0;

    // ------------------------------------------------------------------ exclusions

    public List<ExclusionRow> Exclusions() =>
        Query("SELECT kind, value FROM exclusion ORDER BY kind, value", r => new ExclusionRow(r.GetString(0), r.GetString(1)));

    public void AddExclusion(string kind, string value) =>
        Exec("INSERT OR IGNORE INTO exclusion(kind, value) VALUES ($k, $v)", ("$k", kind), ("$v", value));

    public bool RemoveExclusion(string kind, string value) =>
        Exec("DELETE FROM exclusion WHERE kind = $k AND value = $v", ("$k", kind), ("$v", value)) > 0;

    // ------------------------------------------------------------------ reports

    public void SaveReport(ReportRow r) =>
        Exec("INSERT OR REPLACE INTO report(year, generated_at, finalized, json) VALUES ($y, $g, $f, $j)",
            ("$y", r.Year), ("$g", AppleTime.ToDb(r.GeneratedAt)), ("$f", r.Finalized ? 1 : 0), ("$j", r.Json));

    public ReportRow? FinalizedReport(int year) => Query(
        "SELECT year, generated_at, finalized, json FROM report WHERE year = $y AND finalized = 1 ORDER BY generated_at DESC LIMIT 1",
        ReadReport, ("$y", year)).FirstOrDefault();

    public ReportRow? LatestReport(int year) => Query(
        "SELECT year, generated_at, finalized, json FROM report WHERE year = $y ORDER BY generated_at DESC LIMIT 1",
        ReadReport, ("$y", year)).FirstOrDefault();

    /// <summary>Marks one saved report as the year's final version (and no other).</summary>
    public void FinalizeReport(int year, DateTimeOffset generatedAt)
    {
        Exec("UPDATE report SET finalized = 0 WHERE year = $y", ("$y", year));
        Exec("UPDATE report SET finalized = 1 WHERE year = $y AND generated_at = $g", ("$y", year), ("$g", AppleTime.ToDb(generatedAt)));
    }

    static ReportRow ReadReport(SqliteDataReader r) =>
        new(r.GetInt32(0), AppleTime.FromDb(r.GetValue(1))!.Value, r.GetInt64(2) != 0, r.GetString(3));

    // ------------------------------------------------------------------ plumbing

    SqliteCommand Command(string sql)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = _tx;
        return cmd;
    }

    int Exec(string sql, params (string name, object? value)[] args)
    {
        using var cmd = Command(sql);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    T Scalar<T>(string sql) { using var cmd = Command(sql); return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T)); }

    long LastId() => Scalar<long>("SELECT last_insert_rowid()");

    List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string name, object? value)[] args)
    {
        using var cmd = Command(sql);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    public void Dispose()
    {
        _conn.Dispose();
        SqliteConnection.ClearAllPools();
    }
}
