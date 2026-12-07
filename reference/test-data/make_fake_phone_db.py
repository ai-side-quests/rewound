import sqlite3, sys, random, datetime as dt
path, bump = sys.argv[1], int(sys.argv[2])
db = sqlite3.connect(path); db.execute("PRAGMA journal_mode=WAL")
c = db.cursor()
c.executescript("""
CREATE TABLE item (item_pid INTEGER PRIMARY KEY, media_type INTEGER, item_artist_pid INTEGER, album_pid INTEGER, album_artist_pid INTEGER, genre_id INTEGER, date_added REAL);
CREATE TABLE item_extra (item_pid INTEGER PRIMARY KEY, title TEXT, total_time_ms INTEGER);
CREATE TABLE item_stats (item_pid INTEGER PRIMARY KEY, has_been_played INTEGER, date_played REAL, play_count_user INTEGER, play_count_recent INTEGER, date_skipped REAL, skip_count_user INTEGER, user_rating INTEGER);
CREATE TABLE item_artist (item_artist_pid INTEGER PRIMARY KEY, item_artist TEXT);
CREATE TABLE album (album_pid INTEGER PRIMARY KEY, album TEXT, album_artist_pid INTEGER);
CREATE TABLE album_artist (album_artist_pid INTEGER PRIMARY KEY, album_artist TEXT);
CREATE TABLE genre (genre_id INTEGER PRIMARY KEY, genre TEXT);
CREATE TABLE container (container_pid INTEGER PRIMARY KEY, name TEXT, distinguished_kind INTEGER);
CREATE TABLE container_items (container_pid INTEGER, item_pid INTEGER, position INTEGER);
""")
A = [("Ella Langley","Country"),("Tate McRae","Pop"),("Lil Yachty","Hip-Hop/Rap"),("Sea Shanty Crew","Folk"),("Linkin Park","Rock")]
r = random.Random(4)
def apple(d): return (d - dt.datetime(2001,1,1)).total_seconds()
pid = -9000000000000000000   # negative pids like real 64-bit ids
items = []
for ai,(a,g) in enumerate(A,1):
    c.execute("INSERT INTO item_artist VALUES (?,?)",(ai,a)); c.execute("INSERT INTO album_artist VALUES (?,?)",(ai,a))
    c.execute("INSERT INTO album VALUES (?,?,?)",(ai,f"{a} Hits",ai)); c.execute("INSERT INTO genre VALUES (?,?)",(ai,g))
    for s in range(6):
        pid += 7777; items.append(pid)
        plays = r.randint(0,60) + (bump if s==0 else 0)
        c.execute("INSERT INTO item VALUES (?,?,?,?,?,?,?)",(pid,8,ai,ai,ai,ai,apple(dt.datetime(2026 if s>3 else 2022,3,1))))
        c.execute("INSERT INTO item_extra VALUES (?,?,?)",(pid,f"{a.split()[-1]} Track {s+1}" + (" (feat. Lil Yachty)" if s==2 and ai==1 else ""), 180000+s*1000))
        c.execute("INSERT INTO item_stats VALUES (?,?,?,?,?,?,?,?)",(pid,1 if plays else 0, apple(dt.datetime(2026,11,20)) if plays else 0, plays,0,0,r.randint(0,3),80 if s==1 else 0))
# a podcast-ish item that should be excluded (media_type 2)
c.execute("INSERT INTO item VALUES (?,?,?,?,?,?,?)",(1,2,1,1,1,1,0)); c.execute("INSERT INTO item_extra VALUES (1,'Podcast Ep',3600000)"); c.execute("INSERT INTO item_stats VALUES (1,1,0,999,0,0,0,0)")
for cp,name,kind,sel in [(10,"Shanties",0,items[18:24]),(11,"Current Pump",0,items[0:3]+items[12:15]),(12,"Music",4,items)]:
    c.execute("INSERT INTO container VALUES (?,?,?)",(cp,name,kind))
    for pos,i in enumerate(sel): c.execute("INSERT INTO container_items VALUES (?,?,?)",(cp,i,pos))
db.commit()
# leave data in WAL: copy files while connection open
import shutil, os
dest = sys.argv[3]; os.makedirs(dest, exist_ok=True)
for suf in ("","-wal","-shm"):
    if os.path.exists(path+suf): shutil.copy(path+suf, os.path.join(dest,"MediaLibrary.sqlitedb"+suf))
print("ok", len(items))
