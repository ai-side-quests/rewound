# Rewound — Specification

*Your year in music, from your own iPhone and iTunes library.*

Rewound is a small Windows app that tracks iPhone/iTunes play counts over time and turns them into a
Spotify-Wrapped-style recap, finds what keeps iTunes and the iPhone from playing or counting songs, and
lets friends compare years — including friends who use Spotify.

- **Users:** a personal project for two people, each on their own PC with their own library.
- **Repo:** `github.com/ai-side-quests/rewound` (public). Only code goes in the repo — never anyone's data.
- **License:** MIT. (The original plan was Python with the GPL-3.0 library `pymobiledevice3`; switching to C#
  with our own iPhone reader removed that requirement.)
- **Read `NOTES.md` before writing code.** It records everything learned while building the prototype,
  including several traps (Apple Music app, cloud-only tracks, iOS schema changes).
- `reference/` holds the working prototype (C# report generator + `iphone_music.py`). Reuse its logic; don't copy its structure.

---

## 1. Users and setup

| | User A (owner) | User B |
|---|---|---|
| PC | own PC | own PC (separate) |
| Library | iTunes for Windows (desktop installer, not the Store app) | iTunes for Windows |
| Subscription | none (no Apple Music, no iTunes Match) | none |
| Sync | cable/Wi-Fi sync through iTunes, selected playlists | same |
| Listens on | iPhone only | iPhone, maybe some on PC |

Assume non-technical users for everything except installation of iTunes itself.

## 2. Platform and stack

- **Windows 10/11, x64.**
- **C# / .NET 10 (LTS)**, published **self-contained** (users don't install .NET), distributed with an **Inno Setup** installer.
- **iPhone access:** Rewound's own read-only client, `src/Rewound.Device`, with no third-party library:
  usbmux (Apple Mobile Device Service, `127.0.0.1:27015`, installed by iTunes) → lockdown session using the
  pair record iTunes already made → AFC, open-for-read only. It never pairs and never writes. Proven against
  a real iPhone on iOS 27 (12/2026); see NOTES §9.
- **iTunes access:** COM interop with the iTunes type library (`iTunes.Application`).
- **UI:** **WPF** window hosting **WebView2** (already on Win10/11) with an HTML/CSS/JS front end. Lets the Wrapped pages reuse the report styling.
- **Tray:** WinForms `NotifyIcon`. Notifications via Windows toast notifications.
- **Storage:** one SQLite database per profile (`Microsoft.Data.Sqlite`) + plain files for exports.
- **Images:** share cards are HTML drawn in an off-screen WebView2 and captured at their exact size (no extra library; WebView2 is already there for the Rewind pages).
- **MP3 repair:** TagLib# for tags + a small frame scanner in C# (see §10). Do not bundle ffmpeg.
- **OCR (Spotify screenshots, skipped for now):** `Windows.Media.Ocr` through the Windows SDK projection.

Keep the installed footprint small and dependencies few; no heavy third-party UI component suites.

## 3. Install, first run, updates

### Installer (Inno Setup)
- System-wide install (owner's choice, 12/2026): `PrivilegesRequired=admin`, install to `Program Files\Rewound`,
  Start Menu entry for all users. Starting with Windows stays per user (HKCU `Run`), so setup sets it as the person
  who started setup (`ExecAsOriginalUser`), and "Open Rewound now" runs as them too. Updates show a UAC prompt.
- Start Menu shortcut, uninstaller registered in Settings > Apps, fixed `AppId` so new versions upgrade in place.
- Final page checkbox: **"Run Rewound in the system tray when Windows starts"** (HKCU `Run` key). Same toggle in Settings.
- Unsigned. README must explain SmartScreen: *More info → Run anyway*.
- Built: `installer/rewound.iss` and `installer/build.ps1` (reads `<Version>` from `Rewound.App.csproj`, publishes
  self-contained win-x64 to `publish/app`, runs ISCC). About 52 MB. The final-page checkbox runs
  `Rewound.exe --tray-mode on|off`, which sets the tray-mode setting and the Run value the same way Settings does,
  then quits; on an upgrade it starts out showing the current state. `AppMutex=Rewound-App-Running` (held by the
  app while it runs) makes setup and the uninstaller ask for Rewound to be closed. Uninstalling removes the Run
  value (if it points at this copy) and the WebView2 cache (`%LocalAppData%\Rewound\WebView2`); the data folder
  and settings stay.

### First-run checks (wizard)
1. **iTunes installed?** Check for iTunes (`HKLM\SOFTWARE\Apple Computer, Inc.\iTunes` or `iTunes.exe` under Program Files) **and** the *Apple Mobile Device Service*. If missing, explain and open `https://www.apple.com/itunes/download/win64` (desktop installer, not Microsoft Store).
2. **Conflicting Apple apps?** If the Store apps **Apple Music**, **Apple Devices** or **Apple TV** are installed (`Get-AppxPackage AppleInc.*`), warn clearly: they restrict iTunes to podcasts/audiobooks. Offer to open Settings > Apps. (See NOTES §1.)
   - **Slow iTunes start:** if "Sync with this iPhone over Wi-Fi" is on for any device (`MobileDeviceWakeupTokens` in iTunes' `com.apple.iTunes.plist`, Store or desktop) and the *Bonjour Service* isn't installed, warn that iTunes will take about 5 minutes to open and how to turn Wi-Fi sync off (NOTES §6). Also shown as a banner on Library health. Built: `Rewound.Core/Diagnostics/WifiSyncCheck.cs` (with a minimal binary plist reader).
3. **Profile:** name (e.g. "Alex"), data folder (default `Documents\Rewound`), link phone (plug in → shows device name → "This is my phone").
4. **First snapshot** + optional **migration** from the prototype (see §12).
5. **Library health scan** (see §10), optional.

### Updates
- On start and once a day in tray mode: `GET https://api.github.com/repos/ai-side-quests/rewound/releases/latest`.
- Follow redirects (repo/org may be renamed); persist the final URL.
- If newer: toast + Settings banner → download the installer asset → run it (upgrades in place). Never auto-install silently.
- Releases are built by GitHub Actions (§13), so the updater only ever downloads from Releases.
- Built: `Rewound.Core/Updates/UpdateCheck.cs` (the API call, release parsing, version compare, download) and
  `Rewound.App/Services/Updater.cs` (timing, notification, Settings > Updates card). Checks 20 s after start, then
  hourly looks whether 24 h have passed; can be turned off (`CheckForUpdates`). Only `api.github.com` is asked and
  only a `github.com` `browser_download_url` for an asset named `Rewound-Setup-*.exe` is downloaded, over HTTPS,
  with a generic `Rewound/x.y.z` User-Agent; the file's size and SHA-256 (the asset's `digest`) must match. A
  redirected check URL is kept in `UpdateUrl`. Drafts and pre-releases are ignored; a repo with no releases (404) is
  "up to date". One tray notification per version (`UpdateNotified`); a dot on the Settings rail item while one is
  available. Install update: confirm dialog → download to `%TEMP%\Rewound-Update` → Rewound lets go of its
  running mutex, starts the installer with `/SILENT /NORESTART` (Inno Setup elevates itself, so Windows shows UAC)
  and quits; the installer's `[Run]` entry (silent installs only) opens Rewound again with `--updated`, which
  opens the Changelog. Waits while a job (snapshot, health check…) is running. If UAC is declined, Rewound has
  already closed; open it from the Start menu.

## 4. Data model

One profile per PC (multi-profile support is not needed, but don't hard-code anything that prevents it).

SQLite `rewound.db` in the data folder:

- `device(id, udid, name, linked_at, retired_at)` — a profile can have several phones over time.
- `track(id, key, title, artist, album, album_artist, genre, duration_ms, date_added, date_purchased, phone_pid, itunes_pid, first_seen)`
  - `date_added` / `date_purchased`: take the **earliest** known value across phone (`item.date_added`, `item_store.date_purchased`) and iTunes (`DateAdded`, purchase date). Phone and iTunes copies of the same purchase can have different dates (NOTES §5).
  - `key` = normalized `artist|title|album` (lowercase, accents stripped, `feat.` removed, punctuation collapsed). Prefer exact IDs when available (see NOTES §3 on `item_state.persistent_id`).
- `snapshot(id, taken_at, source, device_id, kind, note)` — `source` ∈ phone / itunes / both / import; `kind` ∈ auto / manual / start_of_year / year_end / migration.
- `observation(snapshot_id, track_id, phone_plays, phone_skips, itunes_plays, last_played, rating, phone_linked)` — `phone_linked` (schema 5): whether the
  phone's copy had a sync ID; null in older snapshots.
- `reset_event(id, device_id, detected_at, snapshot_id, reason)`
- `playlist_seen(snapshot_id, side, name, track_ids_json)` — each side's playlists as a snapshot saw them.
- `playlist_state(id, name, side, taken_at, track_keys_json)` — unused: it was for a playlist merge that turned out to
  be unnecessary (§9). Kept so existing databases keep their layout.
- `exclusion(kind, value)` — kind ∈ playlist / artist / track.
- `streamed_play(id, service, at, title, artist, album, ms, detailed)` — the user's own streams (schema 6; §6, Music you
  stream). `detailed`: from the extended history (exact times and albums) rather than account data.
- `setting(key, value)`

Keep raw phone DB pulls for the last 10 snapshots (`pulls/`), for diagnostics.

## 5. Snapshots

A snapshot records, for every music track, the phone count and/or the iTunes count at that moment.

- **Phone:** pull `/iTunes_Control/iTunes/MediaLibrary.sqlitedb` **plus `-wal` and `-shm`** via AFC, open a scratch copy, read. (NOTES §3.)
- **iTunes:** read via COM (`LibraryPlaylist.Tracks`), or the shared XML if COM is unavailable.
- **Modes (Settings → Snapshots):** Manual / Automatic / Both.
  - Automatic = tray app polls the usbmux device list every ~30 s; when the linked phone appears (USB or Wi-Fi), take at most one snapshot per day.
  - Manual = "Take snapshot now" button.
- **Reminders (toasts):** first week of January → "Take your start-of-year snapshot" (auto-taken if tray mode and phone seen); a user-chosen month (default December) → "Your year is ready to rewind".
- **Wi-Fi:** works like the cable when iTunes' Wi-Fi sync is on (NOTES §9). Built: `Rewound.Core/Snapshots/PhoneFinder.cs`.
  The cable wins if the phone is there both ways. On Wi-Fi the phone naps, so a phone seen there in the last 2 minutes
  still counts as connected; a snapshot waits up to 2 minutes for it and tries a cut-off read up to 3 times. An
  automatic snapshot waits quietly first, and a phone that has left isn't a failed try. A cut-off pull is deleted.
  `rewound snapshot --wait-phone` does the same from the command line.

## 6. Counting plays (the core — get this right)

### Per-observation value
For each track at each snapshot: `count = max(phone_plays, itunes_plays)` (whichever exists). **Never add them**: after a sync iTunes already includes the phone's plays. Trade-off accepted: phone plays not yet synced while PC plays also exist may be counted one sync late.

### Plays between two snapshots
Walk the observations in time order. For each consecutive pair:
- `delta = new - old` if `new >= old`.
- `delta = new` if `new < old` (**reset** — the counter restarted; everything after the reset is new plays).
- Track missing in the new snapshot → contributes 0 (deleted/removed), not negative.
- Track new since the old snapshot → `delta = new` only if `date_added` is after the old snapshot; otherwise treat its first observation as a baseline (it existed but wasn't tracked yet).
- **Impossible plays:** a rise must fit end to end in the time it had: from when the count was last seen to the song's `last_played` (if that falls in the gap; else the new snapshot), plus one play already under way and a little clock slack. A rise that doesn't fit isn't counted at all (a damaged file the phone "finishes" instantly racks up hundreds of plays, NOTES §5), and the Rewind says so in a footnote. Songs shorter than 30 s or of unknown length aren't checked.

### Whole-device resets
If ≥ 60% of tracks with plays drop at once, or the phone's UDID / library ID changes, record a `reset_event`, show a notice ("Looks like this phone was restored or replaced — your history is safe"), and continue with per-track reset logic. A new phone is linked via "Link a new phone" and keeps the profile's history.

### Periods
- **Year:** from the snapshot nearest Jan 1 (±45 days) to the chosen end snapshot (default: latest). If no snapshot exists near the start, use **first-year mode** (below).
- **First-year mode** (no start-of-year snapshot, e.g. the owner's first year, 2026):
  - Songs **added or purchased during the year**: every play happened this year, so the count is an **exact** yearly count. Show these in a "This year for sure" section and use them for the headline top songs/artists whenever they fill the list.
  - Older songs: counts are all-time. Show them in an "All-time favorites (still playing)" section, filtered to `last_played` in the year, clearly labelled.
  - Minutes listened: report the exact part (new songs) and the all-time part separately; never present the sum as "minutes this year".
- **Monthly / weekly:** allocate each delta to the interval between its two snapshots; if an interval spans several months, split it proportionally by days. Label monthly data "estimated" when snapshot gaps exceed ~10 days.
- **All-time:** everything Rewound has observed.

### Exclusions
Settings → Exclusions: exclude playlists (all tracks in them), artists, or individual tracks from all stats and share files. Seasonal toggle example: "Exclude my Christmas playlist". In the app it's the "Left out of your stats" card: pick a kind, type a few letters, pick a match; each exclusion has a "Bring back". Rewound's own playlists can't be excluded. Plays are still recorded, so removing an exclusion restores them.

### Music you stream
The user's own Spotify listening, from Spotify's *Download your data* (the same files as a friend's, §8), counted with the
library's plays. Built 12/26/2026 (`Rewound.Core/Streaming`, Settings → Music you stream, `rewound streaming`).

- Every music stream is stored with its time, apart from snapshots and observations, so it can be switched off or removed
  without touching the library's counts. Rewound never signs in to Spotify or fetches anything: a button opens Spotify's page.
- **No double counting:** a download replaces what's there for the time it covers. Extended history wins over account data
  in either order; account data (times rounded down to the minute) only fills in before and after it.
- A stream is a play from 30 seconds on. Minutes are the time listened, for every stream, not plays × song length.
- **Matching:** by artist and title, then more loosely as friends' songs are (first-listed artist, no "Remastered"). A match
  adds to the library song; anything else is a song of its own, without a track ID, with the genre the library gives its
  artist (the download has no genres).
- Exclusions apply: a left-out song or artist is left out of the streams too.
- **Holiday songs** can be left out of the streams (a switch, off by default). A left-out Christmas playlist only covers songs in
  the library, and a download doesn't say what a song is, so `HolidaySongs` goes by the title (and the album, when there is
  one): clear ones ("christmas", "jingle bells", "halloween") all year, ones that are also ordinary songs ("Joy to the World",
  "Thriller") only from November 1 to January 6, or in October. The card lists what it found.
- **Counted with streams:** totals, top songs, artists, albums and genres, months, song of the summer, busiest week, seasons,
  and the all-time totals and top lists; so also share images and the user's own share file. The minutes page shows the split.
- **Library only:** Most obsessed, new discoveries, comebacks, most skipped, best new additions, forgotten favorites, the
  discovery timelines, and Rewound playlists (iTunes can't hold a song that's only streamed).
- In first-year mode, streams count in full (they have dates), next to the songs added that year.
- The change in minutes since last year is shown only when both years count the same services.
- Pandora has no download of its own (NOTES §8), so it isn't supported.

## 7. The Wrapped ("Rewind")

Generated on demand with a **"Rewind my year"** button: period = start-of-year snapshot → now (or any chosen snapshot). Can be regenerated; a "Finalize year" action marks the version used for next year's comparisons.

Sections (each a full-screen "story" page in the app, also exportable):
1. **Minutes listened** (+ hours, + % vs last year).
2. **Top songs** (10 shown, 50 stored) with ▲/▼/NEW vs last year.
3. **Top artists** (10), **top albums** (10), **top genres** (5).
4. **Your year by month** — top song and artist per month, minutes per month chart; **song of the summer**; **busiest week**; seasonal breakdown.
5. **New discoveries** — artists with no plays before this year.
6. **Comeback** — artist/song with big plays this year after near-zero last year (needs ≥ 2 years of data; hide otherwise).
7. **Most skipped** (phone `skip_count_user` deltas).
8. **Best new additions** — songs added this year, by plays (exact counts; see first-year mode).
9. **Most obsessed** — plays per day since the song was added/purchased (`plays / days owned`, minimum 14 days owned and 10 plays). Evens out new songs against old ones; e.g. 140 plays in 5½ months beats 140 plays over ten years. Show top 10 with "x plays a day/week". Only plays of this copy count: a re-bought song that took over the old copy's plays starts over (those plays stay in the all-time lists).
10. **Discovery timeline** — when each artist first entered the library (earliest `date_added`/`date_purchased` of any of their tracks): artists discovered this year by month, "the month you found <artist>", biggest adding/buying month, and how many new artists/songs per month. Works from day one; doesn't need snapshots.
11. **All-time** view across every year recorded, including a full discovery timeline across years. Built 12/23/2026 (`AllTimeBuilder`, `rewound alltime`): "All time" next to the year on the Rewind page.
    - Totals and top lists use every play the counters remember, before the first snapshot included. Copies of a song (same artist and title) are one song, and plays copied from one copy to another count once.
    - Finds by year use the earliest added/purchased date: new songs, new artists, the most-played song and artists found that year. **Mass additions** (a day with 50+ songs by 20+ artists: a moved or imported library) are left out and named; an artist whose first song came in one reads "since YYYY or before".
    - The recorded years side by side, each counted as its own Rewind, appear from the second year on; a first-year-mode year is marked, since it only has the songs added that year.
    - Share images: the same cards except By month. It can't be finalized.

Data quality notes (genre missing, estimated months) appear as small footnotes, never as errors.

### Share images
PNGs, story size 1080×1920 plus a square 1080×1080 variant: summary card, top songs, top artists, top genres, by-month. "Save all" exports to a folder; "Copy" puts one on the clipboard. Built 12/13/2026: Rewind → Share opens a panel of the cards in either size; Save all writes both sizes to `Pictures\Rewound\Rewind {year}`. The cards are `Web/share.*`, drawn in a web view in a small window far off screen and captured through the DevTools protocol (`Emulation.setDeviceMetricsOverride` at scale 1, then `Page.captureScreenshot`), so they come out at 1080 px wide whatever the screen scaling. They show the profile name, the year and music only, and respect exclusions.

### Rewound playlists (pushed to iTunes → synced to the phone)
Turn Wrapped results into real playlists the user can play on their phone.

- Created in iTunes via COM inside a **"Rewound" playlist folder** (`CreateFolder`, then create playlists in it; verify the folder API on a real iTunes install and fall back to a `Rewound · ` name prefix if moving into folders isn't supported).
- Names like `Rewound · 2026 Top 50`. One set per year; once a year is **finalized**, its playlists are frozen. The current year's playlists refresh after each snapshot or on demand.
- Playlists (each can be toggled in Settings):
  - **Top 50 of the year**, in rank order.
  - **Most Obsessed**: the top 25 by plays per day owned.
  - **Comebacks**: songs and artists with a big jump this year after near-zero last year (needs 2+ years of data).
  - **New Discoveries**: the most-played songs by artists first added this year.
  - **Year by Month**: each month's #1 song, in month order.
  - **Forgotten Favorites**: high all-time plays but not played in the last 6 months. Always available, no snapshots needed.
  - **Most Skipped**: off by default (it's a "maybe delete these" list).
- Only songs that exist as **local files in iTunes** can be added. Skip cloud-only or missing tracks and list them in the result.
- **Rewound owns these playlists.** Track them by iTunes persistent ID. Update them in place (clear and re-add in order). Never touch any other playlist. Exclude them from play-count stats, so they don't skew "playlist" exclusions.
- If the user renames or deletes one, respect that: stop managing it rather than recreating it, with a "Recreate" button on its card.
- **Where:** a Playlists page (Ctrl+5) with a card per playlist (its songs, an on/off switch, its state in iTunes) and
  "Update my playlists": a dry run in iTunes, then a confirm dialog, then the changes. Updating is on demand for now;
  refreshing by itself after each snapshot would change iTunes without a preview, so it waits for an opt-in setting.
  CLI: `rewound playlists [--songs] [--apply]`.
- Songs come from the year's Rewind (WrappedReport): Top 50 = `TopSongs` (in first-year mode, merged with
  `AllTimeFavorites` by the plays the Rewind shows for each, so older songs still played make it), Most Obsessed = `MostObsessed` (25 kept), Year by Month = each month's `TopSong`, New Discoveries =
  `NewDiscoverySongs`, Comebacks = `ComebackSongs`, Forgotten Favorites = `ForgottenFavorites` (at least 10 all-time
  plays, none in the six months before the end snapshot), Most Skipped = `MostSkipped`.
- Stored in `rewound_playlist(kind, year, name, itunes_pid, updated_at, track_ids_json, stopped)` (schema 3); the
  folder's persistent ID is a setting.
- With **Entire music library** sync (the owner's setting), new playlists reach the phone automatically on the next sync. After creating them, show "Sync your phone in iTunes to get these."
- The iTunes COM API **can't create smart playlists**, because there's no way to set smart rules. So Rewound playlists are regular playlists that Rewound keeps current. Optionally, the app's help page can suggest smart-playlist recipes the user builds by hand (e.g. Heavy Rotation: Plays > 20 and Last Played in 30 days).

## 8. Comparing with friends (up to 10 people)

### Share file
"Export share file" → `Name 2027.rewound` (JSON, schema-versioned): name, year, totals, top 50 songs/artists/albums, top genres, monthly minutes, app version. **Highlights only — no library, no file paths, no device IDs.** Respects exclusions.
- Built: `Rewound.Core/Friends/ShareFile.cs`. JSON is camelCase with `format: "rewound-share"` and `schema: 1`; reading refuses another format, a newer schema, a year outside 2000–2200 or a blank name, and trims what it keeps (text ≤ 200 characters, lists ≤ 50, no negatives, 12 months). Files over 2 MB are refused. In a first year, `note` says the top lists count only songs added that year.
- Friends are stored in the profile's database (`friend` table, schema 4): one per name and year, the share file JSON kept as given. Up to 9 friends a year (10 people with you). Adding one with the same name and year asks before replacing it.
- CLI: `share-file [--year] [--name] [--out]`, `friends [list] | add <path> [--name] [--year] | remove <id>`, `compare [--year] [--with <name>]`.

### Spotify friends
- **Data download import (accurate):** accept the zip or folder from Spotify's *Download your data*.
  - Account data: `StreamingHistory_music_*.json` → `{endTime, artistName, trackName, msPlayed}`.
  - Extended history: `Streaming_History_Audio_*.json` → `{ts, master_metadata_track_name, master_metadata_album_artist_name, master_metadata_album_album_name, ms_played, skipped}`.
  - Count a play when `ms_played >= 30000`. Filter to the chosen year. If a Wrapped JSON (top genres etc.) is present, use its genres.
  - Convert to the same share-file shape and treat like any other participant.
  - Built: `SpotifyImport.cs` reads a zip (in memory, 256 MB per file at most) or a folder, prefers extended history when both are present, skips entries with no track name (podcasts, audiobooks), and counts minutes from every music stream (plays from ≥ 30 s ones). Account data's `endTime` is read as UTC. The year defaults to the page's (or the latest year in the data, in the CLI). The person's name is asked for, since the data has none worth using.
- **Screenshot import (fallback; skipped for now, 12/23/2026: the data download is exact and already works):** read Wrapped slide screenshots with Windows' built-in OCR (`Windows.Media.Ocr`) to extract top 5 songs/artists and minutes. Mark as "approximate". Lower priority — build last. *(Not built yet: moved to milestone 7.)*

### Comparison views
- **One-on-one card:** taste match %, shared artists, who listened more, each person's #1.
- **Group (2–10 people):** leaderboard (minutes, songs, artists), **group anthem** (artist/song appearing for the most people), **best match pair** + match grid, **most unique**, **everyone's #1** on one card, **shared favorites** (artists in ≥ half the group).
- Taste match = cosine similarity of artist play-share vectors (weight 0.7) + song vectors (0.3), shown as %.
- All views export as share images.
- Built: `Comparison.cs`. Names are matched loosely: artists by their first-listed name (split on ` & `, ` x `, ` × `, ` / `, `,`, `;`), songs by title and that artist with "Remastered" suffixes dropped. "Who listened more" is left out when the two are within 5%. Most unique needs 3 or more people; an anthem needs 2 or more people to share it. The pair and group cards are share images too (`pair` and `group` in `share.js`), from the Friends page's Share button.

## 9. iTunes ⇄ iPhone: playlists and play counts

Goal: the user never has to delete or rename playlists by hand, and iTunes' play counts match the phone's.

- **Playlists: iTunes' own sync carries them both ways, so Rewound doesn't write them.** Verified 12/13/2026 (NOTES §2)
  with cable/Wi-Fi sync and "Entire music library": a playlist made on the phone is copied into iTunes at the next
  sync, and songs added to or taken out of a synced playlist on the phone are kept in iTunes. The "(from iPhone)"
  duplicates came from the prototype copying playlists into iTunes that iTunes was bringing in anyway.
  - Snapshots still record each side's playlists (`playlist_seen`), read only.
  - A three-way merge into iTunes was built and then removed (12/13/2026): with iTunes doing it too, it created
    duplicates. Revisit only if a setup turns up where iTunes drops the phone's changes (e.g. "Selected playlists"
    sync), and check first that iTunes really loses them.
  - Rewound writes its own playlists (§7), and adds songs to others only to put back what a sync dropped:
- **Songs a sync took out** (a card at the top of the Playlists page, only when there are some; CLI `rewound put-back [--apply]`).
  The one change iTunes loses is a song **bought on the phone** and added to a playlist there before a sync has linked it
  (NOTES §2, found 12/25/2026).
  - Found by comparing each phone snapshot with the one before (`DroppedSongs`): the song left a phone playlist, its phone copy
    wasn't linked then, it's still on the phone, and iTunes never had it in that playlist. A linked song that goes was the user's own change. Rewound's
    playlists, restored phones and playlists that are gone altogether are left out. For snapshots from before schema 5, the
    link is read from the saved phone copy if it's still there; without it the song isn't listed.
  - Not listed once the latest snapshot has it back on either side, after it's put back, or after **Ignore** (setting
    `playlists.dropped_handled`, per loss, so a later one is listed again).
  - Putting back (`ITunesSongRestorer`) is a dry run in iTunes, then the user confirms. It only adds, at the end of the one regular
    playlist with that name. Then "Now sync your iPhone".
  - A snapshot that shows new losses says so in its Results.
  - It needs a snapshot between adding the song and the sync. Automatic snapshots are once a day, so a song bought, added and
    synced after that day's snapshot isn't seen.
- **Play counts** ("Plays iTunes can't see", a card in Library health, §10): raise iTunes `PlayedCount` to the phone's
  value when lower (never lower it), and set `PlayedDate` if newer. Skip and report tracks iTunes refuses
  (`ITUNES_E_OBJECTLOCKED`, see NOTES §4). A dry run in iTunes first, then the user confirms.
  - **Only for songs paired by name**, never for a phone song linked to its iTunes song (`sync_id` = persistent ID): iTunes adds a linked song's new phone plays at every sync, so pushing them too would count them twice after the next sync, and would undo a count the user reset on purpose.
  - Work from the latest snapshot that read both sides and the phone copy it was taken from (the phone can be unplugged). Hold back songs whose plays Rewound didn't count (impossible or copied plays, §6).
  - Ratings aren't pushed: a phone rating reaches iTunes through its own sync.
- **iTunes → phone:** done by iTunes' own Sync. When Rewound changes something the phone should get, tell the user "Now press Sync in iTunes".

## 10. Library health

Scan (on demand, and summarized after each sync):
- **Dead tracks:** iTunes entries whose file is missing ("!") → offer to locate in the music folder (Settings → Music folder) or remove the entry (library only, never files; preview first).
- **Cloud-only purchases:** not downloaded → list + "download in iTunes" instructions.
- **Store-unavailable:** phone/iTunes items that can't play ("not available in your country or region") → list with "search the store / report a problem" links.
- **Corrupted MP3s:** junk bytes between the ID3v2 tag and the first real audio frame (players read the junk as a bogus frame and refuse). Detect: after the ID3 tag, the first frame header isn't followed by a consistent run of frames, or the first consistent run starts later. Fix: copy to `.bak`, rewrite with the junk removed, keep tags + artwork, **no re-encode**, overwrite in place so iTunes keeps the entry's play count and playlists. (Prototype fix: ffmpeg `-c copy -id3v2_version 3 -write_xing 1`; implement the equivalent in C#.)
- **Missing genre / artist** — list, since they degrade stats.
- **Plays iTunes can't see** — the play-count push (§9), worked out from the latest snapshot rather than the scan, so it
  shows whether or not the library was checked.

## 11. Settings

- Profile name; linked phone(s) + "Link a new phone".
- Data folder (move existing data when changed).
- Music folder (for health tools).
- Snapshots: Manual / Automatic / Both; start-of-year and Wrapped reminder months.
- Run in tray at startup (HKCU Run).
- Count source: Phone + iTunes (max) [default] / Phone only / iTunes only.
- Exclusions.
- Music you stream: get, add, switch off or remove the user's Spotify history, and leave out its holiday songs (§6).
- Updates: check now, auto-check on/off.
- Export all data (zip of the data folder) / Import data (for moving PCs).
- Demo mode (synthetic data; never mixes with real data). Skipped 12/23/2026: not needed.
- Diagnostics: "Create diagnostic file" (see §12).

## 12. Robustness

- **iOS schema drift:** resolve tables/columns by introspection (`PRAGMA table_info`), with known alternatives (e.g. `container_item` vs `container_items`). If required fields are missing, show a friendly message and create a **diagnostic zip**: table/column names + row counts, `media_type` distribution, app log, versions. **No track names or personal data** in the diagnostic.
- **Migration from the prototype:** import `Documents\MyRewound\snapshots\*.json` (C# snapshot format, see `reference/myrewound-csharp/Models.cs`), `Documents\MyRewound\phone\pulls\*` (raw phone DBs), and `reports\*.json`. (The prototype was first called MyWrapped; a folder still named `Documents\MyWrapped` is read too.) The owner's first real baseline snapshot (12/2026) must survive.
- **Never write to the phone.** AFC read only.
- **iTunes writes:** only `PlayedCount`, `PlayedDate`, `Rating`, and Rewound's own playlists (§7). Every write path has a preview.
- Logs in `data\logs\`, rotated.

## 13. Repo, build, release

- `Rewound.slnx`; projects under `src/`: `Rewound.Device` (iPhone reader), `Rewound.Core` (store, snapshots,
  counting, Wrapped data), `Rewound.Cli` (command line), `Rewound.App` (WPF app); tests under `tests/` (xUnit).
  Plus `installer/rewound.iss`, `.github/workflows/release.yml`, `README.md`, `LICENSE` (MIT), `SPEC.md`, `NOTES.md`.
- **GitHub Actions** on tag `v*`: `windows-latest` → `dotnet test` → `dotnet publish` (self-contained, win-x64) → Inno Setup (`iscc`) → attach `Rewound-Setup-x.y.z.exe` to the Release.
  - Built: `.github/workflows/release.yml`. The tag must match `<Version>` in `Rewound.App.csproj` or the run fails;
    the Release is titled "Rewound x.y.z", its notes come from the version's entry in `Releases.cs` (the in-app
    changelog) via `installer/release-notes.ps1`, and it isn't marked pre-release (the updater reads `releases/latest`).
    Run by hand (workflow_dispatch) it only builds and keeps the installer on the run for 7 days.
  - Releasing: bump `<Version>`, add the `Releases.cs` entry, commit, then `git tag vX.Y.Z` and push the tag.
- `.gitignore` must exclude build output, any data folders, `*.sqlitedb`, `*.rewound`, Spotify exports, `pulls/`.
- **Commit identity:** set locally for this repo (`git config user.name/user.email`, not global), using the owner's GitHub noreply address.

## 14. Testing

- Unit tests with synthetic data: port the generators in `reference/test-data/` (fake phone DB incl. WAL; fake iTunes XML) to C# test fixtures. Extend them to cover: `container_item` **and** `container_items`, hidden/folder/system containers, `media_type` mixes (only 8 = songs), negative 64-bit PIDs, resets, new phones, tracks added mid-period, exclusions.
- Counting engine: table-driven tests for every rule in §6.
- Spotify importers: fixtures for both JSON formats. The user's own history: both formats in either order, added twice,
  matching, exclusions, and what counts only the library.
- iTunes COM layer behind an interface with a fake for tests; a manual checklist for the real thing (dry-run first).
- Manual end-to-end checklist on a real PC with a real phone before every release.

## 15. Milestones

Build and ship in this order; each milestone should be usable on its own.

1. **Core engine + CLI:** phone pull (C# reader proven on a real phone, 12/2026), iTunes read, SQLite store, snapshots, counting rules, migration from the prototype, Wrapped data as JSON. Tests.
2. **App shell:** WPF + WebView2 window, first-run wizard (iTunes checks), Settings, manual snapshots, the Wrapped story pages.
3. **Tray mode:** auto snapshots on connect, reminders, start-with-Windows.
4. **Library health + play-count push + Rewound playlists** (all with previews). Playlist sync turned out to be iTunes' job (§9).
5. **Share images, share files, comparison (2–10), Spotify data import.**
6. **Installer, GitHub Actions release, updater.**
7. **Nice-to-haves:** Wi-Fi snapshots (0.10.0), the all-time view (0.11.0) and the user's own Spotify history in the Rewind (0.13.0), all done. Screenshot OCR import and demo mode were skipped (12/23/2026).

## 16. Out of scope

- Apple Music app for Windows libraries (encrypted database; see NOTES §1). Require iTunes.
- Writing to the iPhone directly.
- Any server, account system, or cloud upload.
- macOS.
