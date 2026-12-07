import random, sys, datetime as dt
from xml.sax.saxutils import escape
random.seed(int(sys.argv[2]))
out = sys.argv[1]; mode = sys.argv[3]  # base | next
artists = ["Ella Langley","Tate McRae","Chris Stapleton","Zach Bryan","Linkin Park","Sabrina Carpenter","Morgan Wallen","Bad Bunny","Gorillaz","Fleetwood Mac","Daft Punk","Kendrick Lamar","Noah Kahan","Billie Eilish","AC/DC"]
genres = {"Ella Langley":"Country","Tate McRae":"Pop","Chris Stapleton":"Country","Zach Bryan":"Country","Linkin Park":"Rock","Sabrina Carpenter":"Pop","Morgan Wallen":"Country","Bad Bunny":"Latin","Gorillaz":"Alternative","Fleetwood Mac":"Rock","Daft Punk":"Electronic","Kendrick Lamar":"Hip-Hop/Rap","Noah Kahan":"Folk","Billie Eilish":"Alternative","AC/DC":"Rock"}
tracks=[]
r2 = random.Random(1)
pid=0
for a in artists:
    for al in range(2):
        album=f"{a.split()[0]} Album {al+1}"
        for s in range(8):
            pid+=1
            plays = int(r2.paretovariate(1.2)*3)-2
            tracks.append(dict(id=f"{pid:016X}", name=f"{a.split()[-1]} Song {al*8+s+1}", artist=a, album=album, genre=genres[a],
                plays=max(0,plays), dur=r2.randint(150000,300000),
                added=dt.datetime(2026 if (al==1 and a in ("Ella Langley","Tate McRae","Noah Kahan")) else 2019, 5, 1),
                last=dt.datetime(r2.choice([2023,2025,2026,2026]), r2.randint(1,11), r2.randint(1,28))))
if mode=="next":
    for t in tracks:
        t["plays"] += max(0,int(random.paretovariate(1.3)*2)-1)
        t["last"]=dt.datetime(2027,random.randint(1,11),5)
    # boost a few to create a different top 10
    for t in random.sample(tracks,6): t["plays"]+=random.randint(40,90)
    # brand-new artist added in 2027
    for s in range(6):
        pid+=1
        tracks.append(dict(id=f"{pid:016X}", name=f"Chappell Song {s+1}", artist="Chappell Roan", album="Midwest", genre="Pop",
            plays=random.randint(10,70), dur=200000, added=dt.datetime(2027,3,1), last=dt.datetime(2027,10,1)))
def d(x): return x.strftime("%Y-%m-%dT%H:%M:%SZ")
with open(out,"w") as f:
    f.write('<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE plist PUBLIC "-//Apple Computer//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">\n<plist version="1.0">\n<dict>\n\t<key>Major Version</key><integer>1</integer>\n\t<key>Tracks</key>\n\t<dict>\n')
    for i,t in enumerate(tracks,1):
        f.write(f'\t\t<key>{i}</key>\n\t\t<dict>\n\t\t\t<key>Track ID</key><integer>{i}</integer>\n\t\t\t<key>Name</key><string>{escape(t["name"])}</string>\n\t\t\t<key>Artist</key><string>{escape(t["artist"])}</string>\n\t\t\t<key>Album</key><string>{escape(t["album"])}</string>\n\t\t\t<key>Genre</key><string>{t["genre"]}</string>\n\t\t\t<key>Kind</key><string>MPEG audio file</string>\n\t\t\t<key>Total Time</key><integer>{t["dur"]}</integer>\n\t\t\t<key>Date Added</key><date>{d(t["added"])}</date>\n')
        if t["plays"]>0:
            f.write(f'\t\t\t<key>Play Count</key><integer>{t["plays"]}</integer>\n\t\t\t<key>Play Date UTC</key><date>{d(t["last"])}</date>\n')
        f.write(f'\t\t\t<key>Persistent ID</key><string>{t["id"]}</string>\n\t\t</dict>\n')
    # a podcast and a video that must be ignored
    f.write('\t\t<key>9998</key><dict><key>Name</key><string>Some Podcast Ep</string><key>Artist</key><string>PodGuy</string><key>Podcast</key><true/><key>Total Time</key><integer>3600000</integer><key>Play Count</key><integer>999</integer></dict>\n')
    f.write('\t\t<key>9999</key><dict><key>Name</key><string>A Movie</string><key>Movie</key><true/><key>Has Video</key><true/><key>Total Time</key><integer>7200000</integer><key>Play Count</key><integer>999</integer></dict>\n')
    f.write('\t</dict>\n\t<key>Playlists</key><array></array>\n</dict>\n</plist>\n')
