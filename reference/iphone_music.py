"""
iphone_music.py - read your iPhone's music library (play counts + playlists) without iTunes sync.

Nothing on the phone is changed: the script copies the phone's music database
(/iTunes_Control/iTunes/MediaLibrary.sqlitedb) over USB and works on the copy.

Commands
  py iphone_music.py pull        Copy the database off the phone
  py iphone_music.py export      Turn the latest copy into "iPhone Library.xml" + playlist .m3u8 files
  py iphone_music.py wrapped     pull + export, then run MyRewound on the phone's play counts
                                 (extra arguments go to MyRewound, e.g. --name Alex, or "snapshot")
  py iphone_music.py itunes      Show what would change in iTunes (play counts, last played, playlists)
  py iphone_music.py itunes --apply   ...and actually update iTunes (never lowers a play count)
  py iphone_music.py inspect     Print the database layout (send this to Claude if something fails)

Needs:  py -m pip install pymobiledevice3        (and  pywin32  for the "itunes" command)
Uses Apple Mobile Device Support, which iTunes installs.
"""

import argparse
import datetime as dt
import os
import plistlib
import re
import shutil
import sqlite3
import subprocess
import sys
import unicodedata
import urllib.parse
from pathlib import Path

PHONE_DB = "/iTunes_Control/iTunes/MediaLibrary.sqlitedb"
APPLE_2001 = dt.datetime(2001, 1, 1, tzinfo=dt.timezone.utc)
UNIX_EPOCH = dt.datetime(1970, 1, 1, tzinfo=dt.timezone.utc)
HERE = Path(__file__).resolve().parent


# ---------------------------------------------------------------- folders ----

def documents_dir() -> Path:
    """Same Documents folder .NET uses (follows OneDrive redirection)."""
    if os.name == "nt":
        import ctypes
        buf = ctypes.create_unicode_buffer(260)
        if ctypes.windll.shell32.SHGetFolderPathW(None, 5, None, 0, buf) == 0:
            return Path(buf.value)
    return Path.home() / "Documents"


def data_dir() -> Path:
    d = Path(os.environ.get("MYREWOUND_DATA") or documents_dir() / "MyRewound")
    (d / "phone" / "pulls").mkdir(parents=True, exist_ok=True)
    return d


def phone_dir() -> Path:
    return data_dir() / "phone"


# ------------------------------------------------------------------- pull ----

def pull() -> Path:
    """Copy the music database (+ its -wal/-shm journal files) off the phone. Read-only."""
    dest = phone_dir() / "pulls" / dt.date.today().isoformat()
    dest.mkdir(parents=True, exist_ok=True)
    print("Reading the music database from your iPhone (unlock it and tap Trust if asked)...")

    for suffix in ("", "-wal", "-shm"):
        remote = PHONE_DB + suffix
        local = dest / ("MediaLibrary.sqlitedb" + suffix)
        if local.exists():
            local.unlink()
        r = subprocess.run([sys.executable, "-m", "pymobiledevice3", "afc", "pull", remote, str(local)],
                           capture_output=True, text=True)
        if r.returncode != 0 or not local.exists():
            if suffix == "":
                msg = (r.stderr or r.stdout).strip().splitlines()
                raise SystemExit("Couldn't read the iPhone. Is it plugged in, unlocked and trusted?\n"
                                 "Is pymobiledevice3 installed (py -m pip install pymobiledevice3)?\n"
                                 + ("Details: " + msg[-1] if msg else ""))
            # journal files are optional
    size = (dest / "MediaLibrary.sqlitedb").stat().st_size
    print(f"  copied {size / 1_048_576:.1f} MB to {dest}")

    # keep the 10 most recent pulls
    pulls = sorted(p for p in (phone_dir() / "pulls").iterdir() if p.is_dir())
    for old in pulls[:-10]:
        shutil.rmtree(old, ignore_errors=True)
    return dest


def latest_pull() -> Path:
    pulls = sorted(p for p in (phone_dir() / "pulls").iterdir()
                   if (p / "MediaLibrary.sqlitedb").exists())
    if not pulls:
        raise SystemExit("No copy of the phone's database yet. Run:  py iphone_music.py pull")
    return pulls[-1]


def open_db(pull_dir: Path) -> sqlite3.Connection:
    """Open a scratch copy so SQLite can fold in the -wal journal without touching the pull."""
    work = phone_dir() / "work"
    shutil.rmtree(work, ignore_errors=True)
    work.mkdir()
    for f in pull_dir.iterdir():
        shutil.copy2(f, work / f.name)
    db = sqlite3.connect(work / "MediaLibrary.sqlitedb")
    db.row_factory = sqlite3.Row
    return db


# ------------------------------------------------------------------ parse ----

def columns(db, table):
    return [r[1] for r in db.execute(f"PRAGMA table_info('{table}')")]


def tables(db):
    return {r[0]: columns(db, r[0]) for r in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}


def to_date(v):
    """Phone dates are seconds since 2001 (Apple) - but accept Unix seconds too."""
    if not v:
        return None
    try:
        v = float(v)
    except (TypeError, ValueError):
        return None
    if v <= 0:
        return None
    base = UNIX_EPOCH if v > 1.2e9 else APPLE_2001
    d = base + dt.timedelta(seconds=v)
    return d if 2000 <= d.year <= 2100 else None


def read_library(db):
    t = tables(db)
    if "item" not in t:
        raise SystemExit("Unexpected database layout (no 'item' table). Run 'inspect' and send Claude the output.")

    def has(table, col):
        return table in t and col in t[table]

    sel = ["i.item_pid AS pid"]
    joins = []
    # (alias, table, join column on item, key column in table)
    def join(alias, table, item_col, key_col):
        if table in t and has("item", item_col) and key_col in t[table]:
            joins.append(f"LEFT JOIN {table} {alias} ON {alias}.{key_col} = i.{item_col}")
            return True
        return False

    def join_pid(alias, table):
        if table in t and "item_pid" in t[table]:
            joins.append(f"LEFT JOIN {table} {alias} ON {alias}.item_pid = i.item_pid")
            return True
        return False

    if not join_pid("x", "item_extra") or not has("item_extra", "title"):
        raise SystemExit("Couldn't find song titles (item_extra.title). Run 'inspect' and send Claude the output.")
    sel.append("x.title AS title")
    sel.append("x.total_time_ms AS ms" if has("item_extra", "total_time_ms") else "0 AS ms")

    if not join_pid("s", "item_stats") or not has("item_stats", "play_count_user"):
        raise SystemExit("Couldn't find play counts (item_stats.play_count_user). Run 'inspect' and send Claude the output.")
    sel.append("s.play_count_user AS plays")
    sel.append("s.date_played AS last_played" if has("item_stats", "date_played") else "NULL AS last_played")
    sel.append("s.skip_count_user AS skips" if has("item_stats", "skip_count_user") else "0 AS skips")
    sel.append("s.user_rating AS rating" if has("item_stats", "user_rating") else "0 AS rating")

    sel.append("ar.item_artist AS artist" if join("ar", "item_artist", "item_artist_pid", "item_artist_pid") else "'' AS artist")
    sel.append("al.album AS album" if join("al", "album", "album_pid", "album_pid") else "'' AS album")
    sel.append("aa.album_artist AS album_artist" if join("aa", "album_artist", "album_artist_pid", "album_artist_pid") else "'' AS album_artist")
    sel.append("g.genre AS genre" if join("g", "genre", "genre_id", "genre_id") else "'' AS genre")
    sel.append("i.media_type AS media_type" if has("item", "media_type") else "NULL AS media_type")

    # date added lives in different tables across iOS versions
    added = None
    for table in ("item", "item_store", "item_extra", "item_stats"):
        for col in ("date_added", "date_accessed_added"):
            if has(table, col):
                alias = {"item": "i", "item_extra": "x", "item_stats": "s"}.get(table)
                if alias is None and join_pid("st", table):
                    alias = "st"
                if alias:
                    added = f"{alias}.{col}"
                break
        if added:
            break
    sel.append(f"{added} AS date_added" if added else "NULL AS date_added")

    sql = f"SELECT {', '.join(sel)} FROM item i {' '.join(joins)}"
    rows = [dict(r) for r in db.execute(sql)]

    # media_type 8 = songs on recent iOS; if that value isn't used, keep everything
    if any(r["media_type"] == 8 for r in rows):
        rows = [r for r in rows if r["media_type"] == 8]
    rows = [r for r in rows if r["title"]]

    tracks = []
    for r in rows:
        tracks.append({
            "pid": int(r["pid"]) & 0xFFFFFFFFFFFFFFFF,
            "name": r["title"] or "",
            "artist": r["artist"] or "",
            "album": r["album"] or "",
            "album_artist": r["album_artist"] or "",
            "genre": r["genre"] or "",
            "ms": int(r["ms"] or 0),
            "plays": int(r["plays"] or 0),
            "skips": int(r["skips"] or 0),
            "rating": int(r["rating"] or 0),
            "last_played": to_date(r["last_played"]),
            "date_added": to_date(r["date_added"]),
        })

    playlists = []
    ci = next((n for n in ("container_item", "container_items") if n in t), None)
    if "container" in t and ci and "name" in t["container"] and "item_pid" in t[ci]:
        cc = t["container"]
        where = ["c.name IS NOT NULL", "c.name <> ''"]
        if "distinguished_kind" in cc:
            where.append("COALESCE(c.distinguished_kind, 0) = 0")   # skip built-in system lists
        if "is_hidden" in cc:
            where.append("COALESCE(c.is_hidden, 0) = 0")
        if "smart_is_folder" in cc:
            where.append("COALESCE(c.smart_is_folder, 0) = 0")      # folders hold playlists, not songs
        order = "position" if "position" in t[ci] else "ROWID"
        by_pid = {tr["pid"]: tr for tr in tracks}
        for c in db.execute(f"SELECT c.container_pid AS cpid, c.name AS name FROM container c WHERE {' AND '.join(where)}"):
            items = [int(x[0]) & 0xFFFFFFFFFFFFFFFF for x in db.execute(
                f"SELECT item_pid FROM {ci} WHERE container_pid = ? ORDER BY {order}", (c["cpid"],))]
            items = [p for p in items if p in by_pid]
            if items:
                playlists.append({"name": c["name"], "items": items})

    return tracks, playlists


# ----------------------------------------------------------------- export ----

def norm(s: str) -> str:
    s = unicodedata.normalize("NFKD", s or "").encode("ascii", "ignore").decode().lower()
    s = re.sub(r"\(feat[^)]*\)|\[feat[^]]*\]|feat\..*$", "", s)
    return re.sub(r"[^a-z0-9]+", " ", s).strip()


def itunes_xml_path():
    music = Path.home() / "Music"
    for d in (music / "iTunes", Path.home() / "OneDrive" / "Music" / "iTunes"):
        for n in ("iTunes Library.xml", "iTunes Music Library.xml"):
            if (d / n).exists():
                return d / n
    return None


def itunes_files():
    """name/artist -> list of (duration ms, file path) from iTunes' shared XML, if available."""
    p = itunes_xml_path()
    if not p:
        return None, None
    with open(p, "rb") as f:
        lib = plistlib.load(f)
    index = {}
    for tr in lib.get("Tracks", {}).values():
        loc = tr.get("Location", "")
        if not loc.startswith("file://"):
            continue
        path = urllib.parse.unquote(urllib.parse.urlparse(loc).path)
        if re.match(r"^/[A-Za-z]:", path):
            path = path[1:].replace("/", "\\")
        index.setdefault((norm(tr.get("Name", "")), norm(tr.get("Artist", ""))), []).append((tr.get("Total Time", 0), path))
    return index, p


def match(index, t):
    cands = index.get((norm(t["name"]), norm(t["artist"]))) or []
    if not cands:
        return None
    return min(cands, key=lambda c: abs((c[0] or 0) - t["ms"]))[1]


def export():
    src = latest_pull()
    tracks, playlists = read_library(open_db(src))
    out = phone_dir()

    plist_tracks, id_of = {}, {}
    for n, t in enumerate(tracks, start=1):
        id_of[t["pid"]] = n
        d = {"Track ID": n, "Name": t["name"], "Artist": t["artist"], "Album": t["album"],
             "Genre": t["genre"], "Kind": "iPhone audio", "Total Time": t["ms"],
             "Persistent ID": f"{t['pid']:016X}"}
        if t["album_artist"]:
            d["Album Artist"] = t["album_artist"]
        if t["plays"]:
            d["Play Count"] = t["plays"]
        if t["skips"]:
            d["Skip Count"] = t["skips"]
        if t["rating"]:
            d["Rating"] = t["rating"]
        if t["last_played"]:
            d["Play Date UTC"] = t["last_played"].replace(tzinfo=None)
        if t["date_added"]:
            d["Date Added"] = t["date_added"].replace(tzinfo=None)
        plist_tracks[str(n)] = d

    lib = {"Major Version": 1, "Minor Version": 1, "Application Version": "iphone_music.py",
           "Tracks": plist_tracks,
           "Playlists": [{"Name": p["name"], "Playlist Items": [{"Track ID": id_of[i]} for i in p["items"]]}
                         for p in playlists]}
    xml = out / "iPhone Library.xml"
    with open(xml, "wb") as f:
        plistlib.dump(lib, f, sort_keys=False)

    played = [t for t in tracks if t["plays"]]
    print(f"  {len(tracks):,} songs on the phone, {len(played):,} played, "
          f"{sum(t['plays'] for t in tracks):,} total plays, {len(playlists)} playlists")
    print(f"  wrote {xml}")

    # Playlists as .m3u8 pointing at the matching files in your iTunes library
    index, ixml = itunes_files()
    pl_dir = out / "playlists"
    shutil.rmtree(pl_dir, ignore_errors=True)
    pl_dir.mkdir()
    by_pid = {t["pid"]: t for t in tracks}
    missing_lines = []
    for p in playlists:
        safe = re.sub(r'[<>:"/\\|?*]', "_", p["name"]).strip() or "Playlist"
        lines, missing = ["#EXTM3U"], 0
        for pid in p["items"]:
            t = by_pid[pid]
            path = match(index, t) if index else None
            if path:
                lines += [f"#EXTINF:{t['ms'] // 1000},{t['artist']} - {t['name']}", path]
            else:
                missing += 1
                missing_lines.append(f"{p['name']}: {t['artist']} - {t['name']}")
        (pl_dir / f"{safe}.m3u8").write_text("\n".join(lines) + "\n", encoding="utf-8")
        found = len(p["items"]) - missing
        print(f"  playlist {p['name']!r}: {len(p['items'])} songs"
              + (f", {found} matched in iTunes" if index else ""))
    if not index:
        print("  (iTunes' shared XML not found, so .m3u8 files list no songs yet. Turn on Edit > Preferences >"
              " Advanced > 'Share iTunes Library XML' and run export again.)")
    if missing_lines:
        (out / "not in iTunes.txt").write_text("\n".join(missing_lines) + "\n", encoding="utf-8")
        print(f"  {len(missing_lines)} playlist songs aren't in your iTunes library - see 'not in iTunes.txt'")
    return xml


# ----------------------------------------------------------------- iTunes ----

def update_itunes(apply: bool):
    try:
        import win32com.client
    except ImportError:
        raise SystemExit("Needs pywin32:  py -m pip install pywin32")

    tracks, playlists = read_library(open_db(latest_pull()))
    print("Connecting to iTunes...")
    app = win32com.client.gencache.EnsureDispatch("iTunes.Application")
    lib_tracks = app.LibraryPlaylist.Tracks

    index = {}
    for i in range(1, lib_tracks.Count + 1):
        tr = lib_tracks.Item(i)
        index.setdefault((norm(tr.Name), norm(tr.Artist)), []).append(tr)

    def find(t):
        c = index.get((norm(t["name"]), norm(t["artist"]))) or []
        return min(c, key=lambda x: abs(x.Duration * 1000 - t["ms"])) if c else None

    def why(tr):
        """Best guess at why iTunes refused a change."""
        try:
            loc = win32com.client.CastTo(tr, "IITFileOrCDTrack").Location
            if not loc:
                return "iTunes can't find the file (shows '!' in iTunes)"
            if not os.path.exists(loc):
                return f"file missing: {loc}"
            if not os.access(loc, os.W_OK):
                return f"file is read-only: {loc}"
            return f"file: {loc}"
        except Exception:
            return "not a local file (cloud/purchase not downloaded?)"

    changes, unmatched, failed = 0, [], []
    for t in tracks:
        if not t["plays"]:
            continue
        tr = find(t)
        if tr is None:
            unmatched.append(f"{t['artist']} - {t['name']}")
            continue
        old = tr.PlayedCount
        if t["plays"] > old:
            label = f"{t['artist']} - {t['name']}"
            if apply:
                try:
                    tr.PlayedCount = t["plays"]
                    if t["last_played"]:
                        tr.PlayedDate = t["last_played"].astimezone().replace(tzinfo=None)
                except Exception:
                    failed.append(f"{label}  [{why(tr)}]")
                    print(f"  SKIPPED  {label}")
                    continue
            changes += 1
            print(f"  plays {old:>4} -> {t['plays']:<4} {label}")
        if apply and t["rating"] and not tr.Rating:
            try:
                tr.Rating = t["rating"]
            except Exception:
                pass

    existing = {app.LibrarySource.Playlists.Item(i).Name for i in range(1, app.LibrarySource.Playlists.Count + 1)}
    by_pid = {t["pid"]: t for t in tracks}
    for p in playlists:
        name = p["name"] if p["name"] not in existing else f"{p['name']} (from iPhone)"
        if name in existing:
            print(f"  playlist {name!r} already exists - skipped")
            continue
        found = [x for x in (find(by_pid[i]) for i in p["items"]) if x is not None]
        added = len(found)
        if apply and found:
            pl = win32com.client.CastTo(app.CreatePlaylist(name), "IITUserPlaylist")
            added = 0
            for tr in found:
                try:
                    pl.AddTrack(tr)
                    added += 1
                except Exception:
                    pass
        print(f"  playlist {name!r}: {added} of {len(p['items'])} songs")

    if failed:
        (phone_dir() / "couldn't update.txt").write_text("\n".join(failed) + "\n", encoding="utf-8")
        print()
        print(f"{len(failed)} songs iTunes wouldn't change - reasons in 'couldn't update.txt':")
        for line in failed[:5]:
            print("   ", line)

    print()
    print(f"{changes} play counts {'updated' if apply else 'would be raised'};"
          f" {len(unmatched)} played songs not found in iTunes.")
    if unmatched:
        (phone_dir() / "not in iTunes.txt").write_text("\n".join(unmatched) + "\n", encoding="utf-8")
    if not apply:
        print("Nothing was changed. Run again with --apply to make these updates.")


# ---------------------------------------------------------------- inspect ----

def inspect():
    db = open_db(latest_pull())
    for name, cols in sorted(tables(db).items()):
        n = db.execute(f"SELECT COUNT(*) FROM '{name}'").fetchone()[0]
        print(f"{name} ({n} rows): {', '.join(cols)}")
    if "item" in tables(db) and "media_type" in columns(db, "item"):
        print("media_type counts:", dict(db.execute("SELECT media_type, COUNT(*) FROM item GROUP BY 1").fetchall()))


# ------------------------------------------------------------------- main ----

def run_myrewound(xml: Path, extra):
    exe = HERE / "app" / "MyRewound.exe"
    cmd = [str(exe)] if exe.exists() else ["dotnet", str(HERE / "app" / "MyRewound.dll")]
    return subprocess.call(cmd + ["--library", str(xml)] + extra)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("command", choices=["pull", "export", "wrapped", "itunes", "inspect"])
    ap.add_argument("--apply", action="store_true", help="itunes: actually make the changes")
    args, extra = ap.parse_known_args()

    if args.command == "pull":
        pull()
    elif args.command == "export":
        export()
    elif args.command == "inspect":
        inspect()
    elif args.command == "itunes":
        update_itunes(args.apply)
    elif args.command == "wrapped":
        pull()
        xml = export()
        print()
        sys.exit(run_myrewound(xml, extra))


if __name__ == "__main__":
    main()
