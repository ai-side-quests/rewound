# NOTES — what we learned building the prototype (Dec 4–5, 2026)

Read this before implementing. Each item cost real time to discover.

## 1. Apple Music app for Windows is a dead end — require iTunes

- The Microsoft Store **Apple Music** app has **no library XML export**, no scripting/COM, and no import/export.
- Its library (`Music\Apple Music\Apple Music Library.musiclibrary\Library.musicdb`) is an `hfma` file:
  zlib-compressed and AES-encrypted with a static key. Open-source parsers (amlx, AppMusicLibParser)
  deliberately do not ship the key "for legal reasons". **We decided not to pursue it.** Don't add it. (`reference/myrewound-csharp/Program.cs` still calls the removed `MusicDbReader`, so the reference C# won't compile as-is; it's there to read, not to build.)
- Installing **Apple Music, Apple Devices or Apple TV** (Store apps) **cripples iTunes**: iTunes then shows only
  podcasts and audiobooks. iTunes works normally again once those apps are uninstalled.
- When the owner switched back, iTunes reopened its **old pre-Apple-Music library**: playlists and play counts were
  stale, and songs added later were missing. The phone had the current state. That's why "phone → iTunes"
  recovery exists.
- Media files stayed in the `iTunes\iTunes Media` folder. The `Apple Music` folder only held artwork.
  Music folders are often on another drive, so never assume `C:\Users\…\Music`.

## 2. Syncing facts (no subscription)

- **Sync Library / iCloud Music Library requires Apple Music or iTunes Match.** Neither user has one, so
  playlists do **not** sync through the cloud.
- **Cable/Wi-Fi sync is one-way for music: PC → phone.** It was thought to be one-way for playlists too (playlists
  made on the phone wiped at the next sync, the original pain point), but **on 12/13/2026 (iOS 27.2, iTunes 12.13.12)
  a playlist made on the phone was copied into iTunes by the sync itself**, keeping the phone's ID as its persistent
  ID. On the phone, such a playlist has `container.sync_id = 0` (never synced); a synced one has `sync_id` = the
  iTunes playlist's persistent ID. Rewound had also created it before the sync, so iTunes ended up with two. **Edits on the phone to an existing playlist are kept too:**
  the same day, a song added to and another removed from a synced playlist on the phone were both in iTunes after a
  plain sync, with nothing done by Rewound. So with this setup playlists sync both ways by themselves; the
  "(from iPhone)" mess below came from the prototype copying playlists into iTunes that iTunes was bringing in anyway.
  Rewound's playlist merge was removed for this (SPEC §9); it writes only its own playlists, and puts back what the next point describes.
- **Except songs bought on the phone: a sync takes those out of the playlist** (found 12/25/2026, iOS 27.3.1, iTunes 12.13.12,
  from phone copies before and after two syncs). A song bought on the phone has no `item_store.sync_id` until a sync links it
  to iTunes' own copy. Added to a playlist on the phone before that, it isn't in the iTunes playlist after the sync, and the
  sync then removes it from the phone's as well. A linked song added in the same edit came across. Linking can take more than
  one sync (one song stayed unlinked for 8 days). Once linked, added to the playlist in iTunes and synced, all of them stayed on both sides.
  **The sync that links a song also sets its phone play count to 0**, and iTunes never gets those plays; only
  snapshots taken before it have them (the counter treats the drop as a restart, so the totals keep them).
- Phone play counts **are** copied back into iTunes during a sync.
- **The owner's sync setting is "Entire music library"** (with videos and voice memos), **not** "Selected playlists". Selected playlists would only sync songs that are in a playlist and would remove the rest from the phone. With Entire library, iTunes manages the phone's playlists, and you can't delete them in iTunes' device view. To clean up a stray playlist, delete it on the phone, then sync.
- **Automatic sync takes two settings**, and iTunes syncs by itself only when both allow it (found 12/10/2026 by switching
  each one and comparing the files, iTunes 12.13.12 for Windows. Rewound read both, read only, while it still merged playlists; that check was removed
  with the merge, so this is for reference):
  - "Prevent iPods, iPhones, and iPads from syncing automatically" (Edit > Preferences > Devices), for every device.
    It grays out the phone's own checkbox. Stored on the PC in `com.apple.iTunes.plist` (Store build:
    `%LOCALAPPDATA%\Packages\AppleInc.iTunes_*\LocalCache\Roaming\Apple Computer\Preferences\`), a binary plist whose
    `pref:130:Preferences` value is a 72,832-byte record: byte 14,479 is 1 when Prevent is on, 0 when off. No marker
    nearby, so it's only trusted at exactly that record size.
  - "Automatically sync when this iPhone is connected" (the phone's Summary page). iTunes writes it **to the phone** when
    it applies the phone's settings (that runs a sync), in `/iTunes_Control/iTunes/iTunesPrefs`: 1,232 bytes starting
    `frpd`; byte 9 is 1 and byte 174 is 0 when it's on, the reverse when off. (The same block is `iPodPrefs` in
    `iTunesPrefs.plist` next to it.)
- **While iTunes syncs**, the phone has a file `/iTunes_Control/iTunes/iTunesLock` (and an `/Airlock` folder appears).
  A small sync took ~10 seconds. iTunes also copies `PlayCounts.plist` off the phone then, which is how it collects
  the phone's plays.
- **"Transfer Purchases"** only copies iTunes Store purchases, nothing else.
- **"Erase and Sync"** appears when the phone was last synced with a different library. Safe only once iTunes
  holds everything the phone has.
- Apple Music **Replay** needs a subscription; it isn't an option for these users.

## 3. Reading the iPhone's music database

- Path (AFC, read-only): `/iTunes_Control/iTunes/MediaLibrary.sqlitedb`. **Also pull `-wal` and `-shm`**;
  recent changes live in the WAL. Open a scratch copy (SQLite needs to write the `-shm`).
- Pulled with `python -m pymobiledevice3 afc pull <remote> <local>` (CLI used for version stability).
  Worked over USB on a recent iPhone. File was ~12 MB for ~1,000 items.
- **Real schema from a real phone (iOS, Dec 2026)**. Only the relevant columns are shown:
  - `item`: `item_pid, media_type, item_artist_pid, album_pid, album_artist_pid, genre_id, base_location_id, in_my_library, is_compilation, date_added, date_downloaded, …`
  - `item_extra`: `item_pid, title, total_time_ms, year, location, file_size, media_kind, date_modified, …`
  - `item_stats`: `item_pid, user_rating, play_count_user, play_count_recent, has_been_played, date_played, date_skipped, date_accessed, skip_count_user, skip_count_recent, liked_state, …`
  - `item_artist(item_artist_pid, item_artist, …)`, `album(album_pid, album, album_artist_pid, …)`,
    `album_artist(album_artist_pid, album_artist, …)`, `genre(genre_id, genre, …)`
  - `item_state`: includes **`persistent_id`**, `cloud_id`, `purchased_adam_id`, `is_placeholder`, `title`, `location`, …
    `item_state.persistent_id` turned out to equal the phone's own `item_pid`, **not** the iTunes ID.
  - **Exact iTunes match (verified 12/2026): `item_store.sync_id` = the iTunes Persistent ID** (format both as 16 hex
    digits). It matched every song on a real phone. Match on it first; fall back to normalized title/artist + duration
    only when it's 0 or not found (e.g. songs bought on the phone that iTunes hasn't linked yet, see §5).
  - `item_store`: `store_item_id, date_purchased, cloud_status, …`
    **`item.date_added` and `item_store.date_purchased`** feed first-year mode, "most obsessed" and the discovery timeline (SPEC §6–7). Example: a song purchased in June 2026 has only 2026 plays, so its whole count is exact for that year.
  - `container`: `container_pid, distinguished_kind, name, parent_pid, is_hidden, smart_is_folder, smart_criteria, date_created, date_modified, …`
  - **`container_item`** (singular!): `container_item_pid, container_pid, item_pid, position, …`
    The prototype first assumed `container_items` (from older iOS), found no playlists, and had to be fixed.
    Support both names.
- `media_type` counts on a real phone: `{8: ~1,000, 4: 2, 1032: 1, 65536: 7}`. **8 = songs**; filter to 8 when present.
- **`item.in_my_library = 0`:** songs the phone knows about but that aren't in the library, such as ones rated in Apple
  Music years ago (`is_subscription = 1`, no file, no plays, not in any playlist; seen on a real phone 12/2026). They
  appear and vanish by themselves. Rewound skips them unless they have plays.
- PIDs are signed 64-bit; mask with `& 0xFFFFFFFFFFFFFFFF` before hex-formatting.
- Dates are seconds since **2001-01-01 UTC** (Apple epoch). Values above 1.2e9 are probably Unix seconds; handle both.
- System containers have `distinguished_kind != 0`. Also skip `is_hidden = 1` and `smart_is_folder = 1`.
- Matching phone → iTunes by normalized `(title, artist)` + closest duration matched all but one of ~500 played songs.
  Some titles carry junk like `" - <Artist> - <Song>.MP3"` with an empty artist. Normalization must cope.

## 4. iTunes COM gotchas

- Use `win32com.client.gencache.EnsureDispatch("iTunes.Application")`. To add tracks to a playlist:
  `CastTo(app.CreatePlaylist(name), "IITUserPlaylist").AddTrack(track)`.
- `IITTrack.PlayedCount`, `PlayedDate` and `Rating` are writable.
- **Playlist folders work over COM** (verified 12/13/2026, iTunes 12.13.12): `app.CreateFolder(name)` makes a folder
  (a user playlist with `SpecialKind` 4), and `folder.CreatePlaylist(name)` makes a playlist inside it. With "Entire
  music library" sync the folder and its playlists reach the phone as a folder in the Music app (iOS 27). In late-bound
  C# no `CastTo` is needed: `InvokeMember` finds `AddTrack` on the object `CreatePlaylist` returns.
- To take a song out of a playlist, call `Delete` on the track object from **that playlist's** `Tracks` and check its
  `Playlist` property first: `Delete` on a track from the library playlist deletes the song from the library.
- **After a song is taken out of a playlist, every COM object fetched before is stale** (found 12/13/2026): calls on
  it fail with `0xA0040202` "The playlist has been deleted" / "The track has been deleted", even though nothing was
  deleted. That includes the playlist itself, `LibraryPlaylist.Tracks` and library tracks looked up earlier. So fetch
  the playlist again by persistent ID before each `Delete`, and fetch the library and each track again after the
  removals, right before `AddTrack`. (Adding songs doesn't do this: 25 `AddTrack` calls on one object worked.)
- **`ITUNES_E_OBJECTLOCKED` (0xA0040203, -1610350077) "The track is not modifiable"**: raised for **dozens of tracks**
  that were **cloud-only purchases** (in the library but not downloaded). They fail `CastTo(…, "IITFileOrCDTrack")`.
  After they were downloaded in iTunes, the same writes succeeded. **Detect these up front** and tell the user to
  download first. Never crash on the first one; the prototype originally did.
- A connected/syncing phone can also lock the library. The play-count push works fine with the phone unplugged,
  because it uses the last pull.
- Writing play counts is idempotent if you only ever raise them, so re-running is safe.
- **But never push a linked song** (phone `sync_id` = iTunes persistent ID): iTunes adds the phone's plays since the
  last sync (`play_count_recent`) on every sync, so raising iTunes first makes those plays count twice. The prototype
  pushed everything by name; that was only safe right after a sync. In one real library (12/09/2026) all 981 paired
  songs were linked, so the push had nothing to do; it matters for songs re-bought or re-added under a new ID.
- The prototype created **"(from iPhone)"** copies whenever a playlist name existed, and re-runs multiplied them.
  They had to be deleted and renamed by hand several times. **This is what §9 of the spec must eliminate.**
- iTunes `Duration` (COM) is whole seconds, rounded down (measured 12/24/2026: 1-999 ms short, 491 on average); the XML's
  `Total Time` and the phone's `total_time_ms` are exact ms.
- **The Microsoft Store build of iTunes** registers `iTunes.Application` as packaged COM. On 12/06/2026, with iTunes
  open and the phone connected, every client (Rewound and plain PowerShell) waited ~36 s and then got
  `CO_E_SERVER_EXEC_FAILURE` (0x80080005); neither process was elevated. The cause: iTunes can take **~4 minutes**
  to finish starting, and COM fails until it has; afterwards it connected instantly. In auto mode Rewound falls back
  to the shared XML with a warning. Plan for COM to be unavailable sometimes, and never let it block a snapshot.
- **A program running as administrator can't find the Store build's `iTunes.Application`** (`GetTypeFromProgID` gives
  null; verified 12/22/2026: the same build read iTunes fine when not elevated). Easy to hit by starting Rewound from
  an administrator PowerShell. So Rewound, when elevated, starts itself again with Explorer's token
  (`Services/Elevation.cs`, `--reopened`). If that isn't possible (UAC off), it says why iTunes can't be reached, and a
  snapshot falls back to the XML.
- **Store iTunes has no Apple Mobile Device Service.** Its usbmux (`AMDS64\AppleMobileDeviceProcess.exe`, port 27015)
  starts with iTunes, or at sign-in from the package's startup task `AppleMobileDeviceProcess` ("iTunes Mobile Device
  Helper"), which the manifest ships **disabled**. Once started it keeps running after iTunes closes, until sign-out.
  So after a restart, with the helper off, nothing can reach the phone even though Windows lists it on USB
  (`USB\VID_05AC&PID_12xx`). Seen 12/07/2026: the helper was off ("disabled by user"), and the tray's automatic
  snapshot couldn't run until iTunes was opened. Only the user can turn a startup task on; Rewound detects it and
  points them to Settings > Apps > Startup.
- The built-in **Music** playlist (SpecialKind 6) still contains **music videos and voice memos**, so filter every
  track. Blank text properties and unset dates come back as null, not empty values.

## 4a. Snapshots that read only one source

- An iTunes-only snapshot can't see phone plays that haven't synced yet. When the phone is read later, those plays
  are real even though their last-played date is before the iTunes-only snapshot. So the "copied plays" check
  (count went up, but last played before the gap began) measures the gap from when the source whose count rose
  last saw the song (or last read at all, for a song new to that source), not from the previous snapshot.
  Getting this wrong discarded 21 songs' real plays after one iTunes-only snapshot.
- Likewise, "added since the previous snapshot" for a new song uses the last snapshot that read every source the
  song is in now.

## 5. Problem tracks seen in a real library

- **Store-unavailable item:** a song showed on the phone, but playing it said
  "This item is currently not available in your country or region". It was a delisted store item with no local
  file, so nothing could be copied. It was re-bought, and its plays were then pushed onto the new copy. Health scan
  should flag these: on the phone, look for no `location` / placeholder state; in iTunes, the track was simply absent.
- **Corrupted MP3:** the ID3v2.3 tag ended at byte 64086, then **28,705 bytes
  of junk** (starting `FF F3…`, which parses as a bogus MPEG-2 16 kHz mono frame) came before the real
  MPEG-1 Layer III 192 kbps stream. The iPhone said "may be corrupted or damaged". Fixed by remuxing with no
  re-encode (`ffmpeg -c copy -map_metadata 0 -id3v2_version 3 -write_xing 1`) and overwriting the file in place
  so the iTunes entry kept its play count and playlists. The file came from an old download store (it had a vendor `PRIV` frame).
- **A damaged file inflates its own play count:** playing a damaged song on the phone fails instantly, and the
  phone counts each failure as a finished play with no skip. A few minutes of tries took one song from 9 plays to 290
  (281 "plays" of a 4½-minute song inside two hours). Rewound throws out rises that can't fit in the time (SPEC §6).
  Then 117 more on one more try, so the rule must hold across several jumps.
  Also: repairing a file on disk doesn't make iTunes send it to the phone; the phone keeps its old copy (check
  `item_extra.file_size` in a fresh pull). Editing the song's info in iTunes and syncing didn't help either. What
  worked: remove the song's download on the phone, then sync, so iTunes copies the fixed file. The phone's new item
  kept the same `sync_id`, so matching to iTunes was unaffected.
- **Permanent "waiting to sync" circles:** a group of songs (ones bought on the phone)
  kept a dotted "waiting to sync" circle in iTunes' device view after several syncs, even
  after authorizing the PC. They play fine on both sides. The phone holds its own store download and iTunes
  downloaded a separate copy later, so iTunes doesn't treat them as the same item. This is cosmetic, so leave it.
  Rewound should match these by metadata, not IDs, and should **not** report them as problems.
- Some old files have garbage metadata (titles ending in `.MP3`, artist `www.youtube.com`). Report them, don't "fix" them automatically.

## 6. Windows environment surprises

- The dev PC had **multiple Python installs**. `py` switched between them, so `pywin32`/`pymobiledevice3` went
  "missing" between runs. Bundling with PyInstaller removes this whole class of problem for users.
- PowerShell 5.1 is the default shell. Paths have spaces, and Documents may be on another drive.
- iTunes "Share iTunes Library XML with other applications" (Edit > Preferences > Advanced) produces
  `iTunes Library.xml`. That's a useful fallback when COM isn't available.
- **iTunes (Microsoft Store version) taking ~5 minutes to open** (seen 12/2026): every launch sat for exactly
  4 min 41 s with no window and no CPU, whether or not the phone was plugged in. Apple's log
  (`%LOCALAPPDATA%\Packages\AppleInc.iTunes_*\LocalCache\Roaming\Apple Computer\Logs\asl.*.log`) shows the gap
  right after `_MobileDeviceLibraryInitRoutine`. Thread stacks showed the main thread in
  `MobileDevice!AMDeviceWakeupOperationSchedule` → `dnssd!DNSServiceResolve` → `connect`: with "Sync with this
  iPhone over Wi-Fi" on, iTunes tries to wake the phone through Bonjour at startup, and the Store iTunes doesn't
  install the Bonjour service, so the connection retries until it times out. Unticking Wi-Fi sync fixed it
  (launch in seconds). Installing Apple's Bonjour service (Bonjour Print Services for Windows 2.0.2,
  https://support.apple.com/en-us/106380 as of 12/2026) also fixes it with Wi-Fi sync left on: iTunes got past
  that step in 1 s. But with Windows 11's LSA protection on (`HKLM\SYSTEM\CurrentControlSet\Control\Lsa`
  `RunAsPPL`), every boot shows "This module is blocked from loading into the Local Security Authority" for
  `Program Files\Bonjour\mdnsNSP.dll` (Bonjour's 2010 name-service add-on, which only lets other apps look up
  `.local` names). The Bonjour service itself still runs and iTunes talks to it directly, so ticking "Don't show this
  message again" is enough. Don't turn LSA protection off for it. Anything that starts iTunes, including COM automation, waits the same 4:41.

## 7. Prototype behaviour to keep

- **Year logic** (`reference/myrewound-csharp/ReportBuilder.cs`): baseline = snapshot nearest Jan 1 (±45 days);
  "lifetime" mode when none exists, with "On Rotation" (last played this year) and "Best New Additions" (added this year).
- Snapshot pruning: keep the first and last snapshot of each month older than 45 days. In SQLite this matters less;
  keep everything unless size becomes an issue.
- Report styling (`HtmlReport.cs`): dark theme, gradient hero, ranked lists with bars and ▲/▼/NEW badges.
  The owner liked it. Use it as the starting point for the story pages.
- Sanity-check numbers from the owner's real library are in `CLAUDE.local.md` (untracked).

## 8. Spotify data download

- Spotify's *Download your data* returns JSON. Account data includes streaming history (artist, track, `msPlayed`)
  and Wrapped data (top genres, number of genres, minutes on top day, top-percentage stats).
  Extended streaming history has per-play timestamps and `skipped`.
- Count a play at ≥ 30 s (common convention). Field names differ between the two formats; see SPEC §8.
- File names seen: account data `StreamingHistory_music_N.json` (older downloads: `StreamingHistoryN.json`, which
  also holds podcasts); extended history `Streaming_History_Audio_YYYY[-YYYY]_N.json` (older: `endsong_N.json`);
  Wrapped `Wrapped2026.json` and similar. Rewound looks for any `topGenres` array in a Wrapped file rather than
  relying on its exact shape, which changes from year to year.
- Extended history entries for podcasts and audiobooks have a null `master_metadata_track_name`; skip them.
- The account data folder also holds identity, address, payment and message files. Rewound opens only the history files (and,
  for a friend, `Wrapped*.json`). Keep downloads out of the repo folder; `.gitignore` covers them in case.
- The page is <https://www.spotify.com/account/privacy/> (Spotify adds the visitor's country itself). It offers three
  packages, checked 12/26/2026: **Account data** (about 5 days; streaming history for the past year only), **Extended
  streaming history** (up to 30 days; the account's whole life) and Technical log information (not needed). Spotify emails
  to confirm the request, and again when the zip is ready. A download stops at the day it was made, so a full year needs
  one requested after New Year's.
- Account data's `endTime` is UTC (checked on a real download, 12/29/2026: the quiet hours come out at night) and has no
  seconds. The same stream in the extended history is up to a minute later.
- **Pandora** has nothing like it (looked 12/26/2026): no export page, only a privacy request
  (<https://www.pandora.com/privacy/redirect/privacychoices> or privacy@pandora.com; SiriusXM's own form doesn't cover
  Pandora). Its policy doesn't say whether the answer has songs with dates, and a reply in its community forum, seen only
  in a search summary, says it doesn't keep a list of what was played.

## 9. Reading the iPhone from C# (12/2026)

The project switched from Python to C#. `pymobiledevice3` (GPL-3.0) was replaced by our own small read-only
client in `src/Rewound.Device`, and it worked against a real iPhone (iOS 27) on the first run:
~13 MB database + ~3 MB `-wal` + `-shm` copied in 0.5 s, integrity check OK, song count and top play counts
matching the prototype's numbers.

- **usbmux:** Apple Mobile Device Service listens on `127.0.0.1:27015`. Messages are a 16-byte little-endian
  header (length, version 1, type 8 = plist, tag) + an XML plist. `ListDevices`, `ReadPairRecord`, `Connect`
  (the port number goes in network byte order).
- **Pair records:** use `ReadPairRecord` over usbmux rather than reading `C:\ProgramData\Apple\Lockdown\*.plist`
  directly. The UDID usbmux reports (`0000XXXX-XXXXXXXXXXXXXXXX`, with a dash) works as the record ID.
- **lockdown (port 62078):** 4-byte big-endian length + XML plist. `QueryType` → `StartSession` (HostID,
  SystemBUID from the pair record) → TLS with the pair record's host certificate as the client certificate.
  On Windows the PEM key is re-imported through PKCS#12, because SChannel can't use ephemeral keys. Then `GetValue`
  (`DeviceName`, `ProductVersion`) and `StartService com.apple.afc`.
- **AFC:** 40-byte header (`CFA6LPAA`, lengths, packet number, operation), little-endian. Rewound only uses
  get-file-info, open with mode 1 (read-only), read, and close. Error 8 = file not found (normal for a missing `-wal`).
- **Wi-Fi works with the same code (tested 12/22/2026, iOS 27.3)** when "Sync with this iPhone over Wi-Fi" is on in
  iTunes and Bonjour is installed (§6). usbmux lists the phone with `ConnectionType` `Network`; lockdown, TLS and AFC
  are the same. Copying a 13 MB database took 3-5 s (cable: 0.5 s).
- **On Wi-Fi the phone naps:** it drops off usbmux's list for a while (7 to 37 s measured) and comes back by itself, over and
  over. Reading it often seems to keep it awake. It can also stop answering without closing the connection, so sockets
  need a timeout. Rewound waits up to 2 minutes for a phone that was just there, and tries a cut-off read again.
- The phone must be connected and unlocked at least once after boot; if it isn't trusted, `StartSession` returns `InvalidHostID`.
- Rewound never pairs; it relies on the trust iTunes already set up.
