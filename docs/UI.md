# Rewound UI design (milestone 2)

How the app window looks and behaves. The shell is native WPF (XAML, CommunityToolkit.Mvvm); only the Rewind story
pages are HTML in WebView2, so they can reuse the report styling and become share images later (SPEC §2, §7).
Everything here is written for Rewound; no code is taken from other projects.

## Layout

```
┌──────────────┬──────────────────────────────────────────────────────┐
│ [icon] Rewound│  Page title (26, semibold)                           │
│ tagline       │  caption (12, secondary)                             │
│ v0.2.0        │                                                      │
│               │  ┌ card ───────────────────────────────────────┐     │
│ ▌⌂ Home       │  │ Card header (16, semibold)                  │     │
│  ▶ Rewind     │  │ ...                                         │     │
│  ◷ Snapshots  │  └─────────────────────────────────────────────┘     │
│ ───────────── │  [ Primary ] [ Secondary ]                           │
│  ⚙ Settings   │  progress card / banners / results                   │
│  ☰ Changelog •│                                                      │
│  ⓘ About      │                                                      │
│               │                                                      │
│ [theme btn]   │                                                      │
│ credits       │                                                      │
├──────────────┴──────────────────────────────────────────────────────┤
│ (● iPhone connected) (● iTunes open)        Working…  Last snapshot 12/06/2026 8:59 PM  12/06/2026 │
└─────────────────────────────────────────────────────────────────────┘
```

- **Window:** 1180 × 840 by default, minimum 1000 × 700, centered; size and maximized state remembered. Title bar
  follows the theme (dark title bar in dark themes, via `DwmSetWindowAttribute` 20).
- **Rail:** 232 wide, its own background, 1 px border on the right.
  - Top (margins 16/22/12/18): 32 px app icon + "Rewound" (subtitle style), then the tagline and the version as captions.
  - Pages: 40 px tall items, radius 8, 4 apart. Each has a 3 px accent bar on the left when selected, an 18 px Segoe Fluent
    icon in a 40 px column, then the name. Hover and selected backgrounds come from the theme.
  - A 1 px line separates the main jobs (Home, Rewind, Snapshots) from the rest (Settings, Changelog, About).
  - Changelog shows an 8 px accent dot while this version's changes are unread.
  - Bottom: the theme button (36 × 36 icon button) and a one-line credit.
- **Page area:** scrollable; content in a column at most 1100 wide, margins 32 (28 at the top).
- **Status bar:** 32 tall, full width, top border. Left: pills. Right: busy text, last snapshot, today's date (captions).
- **Dialogs:** never `MessageBox`. A dimmed overlay over the whole window with a centered card (360–520 wide):
  title, message, then right-aligned buttons (Secondary for Cancel; Primary or Danger for the action).

## Type

| Use | Size | Weight / face |
|---|---|---|
| Page title | 26 | SemiBold, display face |
| Subtitle (rail name, dialog title) | 18 | SemiBold, display face |
| Card header | 16 | SemiBold, display face, 12 below |
| Body | 14 | Segoe UI Variable Text |
| Caption, hints, pills | 12 | secondary color (pills SemiBold) |
| Mono (paths, versions, details) | 13 | Cascadia Mono, Consolas |
| Icons | 16 (18 in the rail) | Segoe Fluent Icons, Segoe MDL2 Assets |

Text renders with display formatting and layout rounding on, so it stays crisp.

## Controls

- **Card:** surface background, 1 px border, radius 12, padding 20, soft drop shadow (blur 18, depth 2, straight down).
- **Buttons:** radius 8, padding 14 × 8, min height 36, hand cursor, half opacity when disabled.
  Primary (accent fill, text-on-accent), Secondary (surface fill, strong border), Danger (red fill), Ghost
  (transparent, hover fill), Icon (36 × 36 ghost with one glyph), Link (accent text, no chrome).
- **Text box:** radius 6, padding 10 × 7, min height 36, strong border that turns accent on focus.
- **Switch:** 40 × 22 track (radius 11) with a 16 px white thumb and an "On"/"Off" label; accent track when on.
  Used for every on/off setting, right-aligned on a row with the setting's name and a hint underneath.
- **Pill:** fully rounded, padding 10 × 3, soft tinted background with matching 12 px SemiBold text.
- **Banner:** 4 px colored bar on the left, soft tinted fill, radius 8, padding 12, an icon before the text.
  Info, Success, Warning, Danger.
- **Progress bar:** 14 tall, fully rounded, track color plus a gradient fill (accent → cyan).
- **Table:** header row on the alt surface with rounded top corners; rows with a bottom border and hover fill;
  a result pill at the end of each row (green, amber, red, or gray for neutral).

## Jobs (snapshot, library health, later sync)

A page that runs a job is laid out as: title and caption → cards with the choices → Run (Primary) and Cancel
(Secondary, only while running) → a progress card (label, percent, bar, sub-label, elapsed time) → result banners →
a Results card (summary, an Open link to any output, and a table of steps: time, action, target, details, result).
One base view model drives this for every job: ask first (return false to stop), then do the work with
steps, log rows and a cancellation token. The status bar shows what's running, and closing the window mid-job asks first.

## Themes

Every color is a named brush swapped live (`DynamicResource`); a theme is one palette file with the same keys.
The theme button steps through **Follow Windows → Dark → Light** (Ctrl+T). With "More color themes" on in
Settings, it opens a menu of every theme instead: each row shows the theme's palette as five small swatches,
its name, an "Animated" pill where it applies, and a check on the one in use.

Brush keys: WindowBackground, Surface, SurfaceAlt, SurfaceHover, Border, BorderStrong, TextPrimary,
TextSecondary, TextDisabled, TextOnAccent, Accent, AccentHover, AccentPressed, AccentSoft, Success(+Soft),
Warning(+Soft), Danger(+Soft, +Hover), Info(+Soft), NavBackground, NavItemHover, NavItemSelected, NavIndicator,
StatusBarBackground, ProgressTrack, ProgressFill (gradient), Overlay, plus the card shadow, three corner radii
(card 12, control 8, input 6) and the display font, so a theme can change its shape too.

| Theme | Feel | Window / surface / border | Text / secondary | Accent | Success / warning / danger |
|---|---|---|---|---|---|
| **Light** | clean gray-white | `#F5F6F8` / `#FFFFFF` / `#E3E6EB` | `#111318` / `#5B6472` | `#2563EB` | `#15803D` / `#B45309` / `#DC2626` |
| **Dark** | near-black blue-gray | `#0F1115` / `#171A21` / `#262B35` | `#E6E8EC` / `#A0A7B4` | `#4F8CFF` | `#4ADE80` / `#FBBF24` / `#F87171` |
| **Laser Show** (animated) | black floor with a faint 40-unit grid, cyan glow, angular | near-black / dark glass / `#2A6478` | `#E6FFFF` / `#8FBCCD` | `#6FC3DF` | `#9BF5E1` / `#FFE64D` / `#F08A1F` |
| **Stage Lights** | black with red lights | `#12181C` / `#182126` / `#2B373E` | `#DDEAF2` / `#9DB0BB` | `#EE5F56` | `#98D2D3` / `#F2C14E` / `#FF6F9C` |
| **Night Drive** | deep navy and steel with an orange light | `#0D1723` / `#14212F` / `#263B4E` | `#E1FFFF` / `#9DBBCE` | `#EC6C2E` | `#5FD4A0` / `#F5C451` / `#FF6B7A` |
| **Daydream** | the light color theme: white and pale blue | `#EAF7FF` / `#FFFFFF` / `#C3E1F3` | `#102236` / `#48647D` | `#1673B5` | `#15803D` / `#B45309` / `#DC2626` |
| **Vinyl** | dark ember brown, orange and pale yellow | `#170603` / `#240804` / `#472012` | `#FBFCB6` / `#D69A64` | `#E05F1D` | `#9BD37A` / `#FBD45C` / `#FF6166` |
| **Cassette** | warm gray, sand, yellow and sky blue | `#33322E` / `#43423E` / `#5F5E57` | `#E3E4DC` / `#D6C9A0` | `#79C3DC` | `#A8D58D` / `#E4DD8C` / `#F79A8A` |

Soft variants are the base color at about 12–20% opacity (about 15% in dark themes). Hover is a step lighter
(dark) or darker (light) than the base. Light themes use a dark text-on-accent only where white wouldn't read.

- **Laser Show** uses radius 3/2/2, the Bahnschrift display face, a cyan glow instead of a drop shadow, and
  semi-transparent cards. Its animation is light streaks (a bright 2 px line with a faint 9 px glow, fading from
  the tail) running along random grid lines behind the page every few seconds, mostly cyan with an occasional
  orange. They stay still when "Animations in animated themes" is off or Windows has animations turned off.
- The Rewind pages (WebView2) get the same palette as CSS custom properties, pushed again on every theme change.
  The pages themselves keep the Rewind look (dark, bright glows) in every theme; only the frame around them follows it.

### Setup (first run)

- Shown at start when setup isn't done and there's no profile in the data folder yet; a profile that already exists
  marks setup done without showing it. Settings has "Run setup again".
- The window gives setup the whole page area (the rail steps aside); a step list on the left, Back and Next below.
- Steps: Welcome; iTunes (iTunes installed, Desktop or Store; Apple's iPhone connection answering on its port;
  none of Apple Music, Apple Devices or Apple TV installed; a warning when Wi-Fi sync will make iTunes take about 5
  minutes to open, NOTES §6); About you (name, data folder); Your iPhone (link);
  MyRewound data (only when that folder exists); First snapshot. Every step can be skipped.
- Nothing makes the profile's database before "About you" (the status bar waits for it).

### The Rewind pages

- `src/Rewound.App/Web/rewind.{html,css,js}`, copied next to the exe and served to WebView2 under a made-up host
  name (`rewind.rewound.example`). The page can't navigate anywhere else, open windows or show browser menus.
- The app sends JSON messages: `theme`, `report` (the same JSON as `rewound wrapped`, or `rewound alltime` with
  `kind: "allTime"`; pages both have share their ids, so switching between them stays on the page), `message` (a note instead of
  pages) and `go`. The page sends `ready`, `pages`, `page` (the one on screen, kept while switching pages) and `shown`.
- It uses `WebView2CompositionControl`, which draws inside the WPF window: dialogs and menus show over it, and its
  size follows the layout on mixed-DPI setups (the HWND-based control didn't). It needs the Windows SDK projection,
  so the app targets `net10.0-windows10.0.19041.0`.
- Library text goes into the page as text nodes, never HTML. Charts: one series, bars at most 24 px, values on hover
  and keyboard focus, the tallest one labeled.
- Story pages can be checked in a browser too: `window.rewind.handle({type: "report", report})` when there's no host.

### Share images

- **Share** on the Rewind page opens a panel in place of the story pages: Story (1080 × 1920) / Square (1080 × 1080)
  radio buttons, thumbnails of the five cards (Summary, Top songs, Top artists, Top genres, By month) each with
  "Copy", then **Save all** (both sizes, to `Pictures\Rewound\Rewind {year}`, then a banner with "Show in folder")
  and **Done**. Leaving the page closes it.
- The cards are `Web/share.{html,css,js}`, served under `share.rewound.example` to a WebView2 in a small window far
  off screen (never shown, never focused). The app sends `card` (card, format, report); the page answers `drawn`.
  The app sets the device metrics to the card's size at scale 1 and captures with `Page.captureScreenshot`.
- Copy puts both a PNG and a bitmap on the clipboard. Images are drawn when the panel opens, kept until the Rewind
  changes.
- Screenshot mode: `--share <folder>` saves every card in both sizes; `--share-panel story|square` shows the panel.
  Both work on the Friends page too (its comparison cards).
- The panel is one control (`Views/Controls/SharePanelView`) used by the Rewind and Friends pages; each page hands it
  a heading, its cards and a Pictures subfolder.

### Friends

- Title with year arrows, a caption (everything stays on this PC), and a banner for results.
- **Your share file:** a one-line summary of what it holds, the first-year note, and **Save my share file…** (asks for
  your name in Settings first if there isn't one).
- **Friends in {year}:** **Add a share file…** (several at once), **Add Spotify data…** (a zip) or "or a folder of it",
  then an inline form asking whose data it is. A row per friend: a Rewound/Spotify pill, the name, minutes, plays,
  top artist and the date added, any note, and Remove (asks first).
- **How you compare** (with a Share button): with 3 or more people, a group card (minutes leaderboard with bars,
  group anthem, best match, most unique taste, shared favorites, everyone's #1, every match as pills); then a card
  per friend (the big match %, both love, songs you both play, who listened more, each #1), then a hint on how the
  match is worked out.
- Share opens the share panel ("Share how you compare"): a group card when there are 3 or more people, then one per
  friend; saved to `Pictures\Rewound\Friends {year}`.

## Settings page

Saved as each change is made (no Save button; typed text saves after a short pause). One card per group, then
"Reset to defaults" and "Stored in <path> · Open folder" at the bottom. A success banner confirms one-off actions;
an error banner has a Dismiss link.

- **Appearance:** Theme (Follow Windows / Light / Dark radio buttons); More color themes (switch, then the six as
  radio buttons with swatches); Animations in animated themes (switch, only with color themes on); Open on (start page).
- **Profile and phones** (SPEC §11): name, linked phones, "Link a new phone", data folder, count source.
- **Snapshots and reminders** (SPEC §5, §11): Run Rewound in the tray when Windows starts (switch; a warning banner
  with "Open startup apps" when Windows has it turned off in its startup apps); Take a snapshot when my iPhone connects;
  Remind me to take a start-of-year snapshot; Tell me when my year is ready to rewind, with a month stepper
  (‹ December ›).
- **Left out of your stats** (SPEC §11 Exclusions): Playlist / Artist / Song radio buttons, a search box (matches show
  after a short pause, up to 8, each with a "Leave out" link; Rewound's own playlists and anything already left out
  aren't offered), then "Left out now": a kind pill, the name, how many songs it covers and a "Bring back" link.
  The Rewind page builds again when the list changes.
- **Music you stream** (SPEC §6): three short steps, then **Get your Spotify data** (opens Spotify's page in the browser),
  **Add your Spotify data…** (one or more zips) or "or a folder of it". A banner says what was added, or that nothing in it was
  new, and which finalized years to finalize again. With data: a row with a Spotify pill, plays, minutes, dates and a
  "Remove" link (confirm dialog), the "Count it in my Rewind" switch, and the "Leave out holiday songs" switch with how many were found and a "See which ones"
  link that lists them. The Rewind page builds again when any of it changes.
- **Updates** (SPEC §3): when a newer version is out, an info banner "Rewound x.y.z is available" (you have, released
  date, size) with a "What's new" link (the GitHub release) and **Install update** (confirm dialog, then a progress
  bar with Cancel while it downloads, then Rewound closes and the installer runs). Then the "Check for updates
  automatically" switch, **Check now** with "You have x.y.z. Last checked MM/DD/YYYY h:mm AM", and a result banner.
  While an update is available the Settings rail item has a dot and the tray menu has "Update to x.y.z…".
- Later milestones add export/import and diagnostics.

App settings (theme, window, start page, changelog seen, update checks) are kept in `%APPDATA%\Rewound\settings.json`; profile
settings stay in the profile's database (SPEC §4).

## Pages and keys

| Page | Key | What |
|---|---|---|
| Home | Ctrl+1 | This year so far, the phone/iTunes state, last snapshot, and "Take a snapshot". |
| Rewind | Ctrl+2 | The year's story pages (WebView2), year arrows, or "All time" next to the year; Share (images), Refresh, Save a copy, Finalize year. |
| Snapshots | Ctrl+3 | Take a snapshot (job pattern) and the history list. |
| Library health | Ctrl+4 | "Check my library" (job pattern; read only); a warning banner when Wi-Fi sync will make iTunes take about 5 minutes to open (NOTES §6; `--slow-itunes` shows it in screenshot mode); then the last check's results: when it ran and what it covered, and a card per kind of problem (damaged MP3s, missing files, songs the iPhone can't play, purchases not downloaded, missing details) with a count pill, what to do, and the songs (first 8, then "Show all"). A file that exists has "Show in folder". The damaged MP3s card has "Repair these files…": a dry run of each repair (rows in Results), a confirm dialog, then the repair. Last, "Plays iTunes can't see" (from the latest snapshot, shown whether or not the library was checked): songs whose iPhone copy isn't linked to iTunes', each with "iTunes X → Y" or why it's held back; "Raise these play counts…" runs a dry run in iTunes, asks, then raises them. |
| Playlists | Ctrl+5 | Rewound's own iTunes playlists for this year (job pattern). "Update my playlists" runs a dry run in iTunes (rows in Results), a confirm dialog, then makes or refreshes them. A card per playlist: its name, a status pill (Not made yet / In iTunes, updated MM/DD/YYYY / Renamed or Deleted in iTunes), an on/off switch, what it is and how many songs, the first 5 songs then "Show all", songs left out because iTunes doesn't have them, and "Recreate" for one renamed or deleted in iTunes. A banner when the year is finalized (its playlists are frozen). Above them, only when there are any: "Songs a sync took out", with a count pill, why it happens, "Put these songs back…" (dry run, confirm dialog, then adds them in iTunes) and a row per song with its playlist, the date it was gone by and an Ignore link. |
| Friends | Ctrl+6 | See "Friends" above. |
| Settings | Ctrl+7 | See above. |
| Changelog | Ctrl+8 | Releases newest first: a version pill, a "Current" pill with a green dot, the date, a title and bullet points. |
| About | Ctrl+9 | Big icon, name, version pill, tagline, description, credit; "This copy" details with **Copy details**, and links to open the data and log folders. |
| Theme | Ctrl+T | The theme button. |
| Help | F1 | How Rewound works (later). |

## Tray mode

- One switch: Rewound starts with Windows (HKCU `Run`, `"Rewound.exe" --tray`) with only its notification-area icon,
  and closing the window hides it there. The first time, a notification says it's still running. Turning tray mode
  off removes the Run value and the icon (and brings a hidden window back).
- The icon is Shell_NotifyIcon on a hidden window of the app's own (no WinForms). Click: open the window. Right-click:
  a native menu, light or dark like the app's theme: **Open Rewound** (default), **Take a snapshot now**, **Your
  Rewind**, then **Quit Rewound**. The tooltip says when the last snapshot was taken, or that one is running.
- Notifications go through the icon, so Windows shows them as toasts; clicking one opens the page it's about.
- While hidden, the status poll slows from 3 to 30 seconds, and leaving the Rewind page frees its web view.
- One Rewound per settings file: starting it again brings the running one's window to the front.
- **Automatic snapshots:** when the linked phone is ready (connected, unlocked, trusted), wait 45 seconds, then take
  the day's snapshot on the Snapshots page like any other (iPhone and iTunes, and only with the phone). At most one a
  day; a failed try is retried after 20 minutes, up to three a day, and the last failure is a notification. The
  first one in January 1–7 is the start-of-year snapshot. Not while setup is on screen.
- **Can't reach the iPhone:** Store iTunes has no Apple Mobile Device Service; its connection runs from the package's
  startup app "iTunes Mobile Device Helper", which ships off (its state is in HKCU
  `…\AppModel\SystemAppData\AppleInc.iTunes_…\AppleMobileDeviceProcess`, `State` 2 or 4 = on). When usbmux doesn't
  answer but Windows lists an iPhone on USB
  (`USB\VID_05AC&PID_12xx`), the iPhone pill turns amber, "Can't reach iPhone", with the fix in its tooltip; in tray
  mode one notification per run says so. Settings and setup's connection check warn while the helper is off, with
  "Open startup apps". Only the person can turn a startup app on, so Rewound never tries.
- **Reminders:** start-of-year (January 1–7, until there's a snapshot from the new year) and "ready to rewind" (from
  the chosen month, when the year has snapshots). Each is a notification once a year in tray mode. Home shows the
  same reminder as a banner with a button (Take a snapshot / Open your Rewind) until it's done or dismissed.

## Status bar (Rewound)

- **iPhone pill:** green "iPhone connected" (device name, and by cable or over Wi-Fi, in the tooltip; it stays green for
  2 minutes while a phone on Wi-Fi naps), gray "No iPhone", amber "iPhone locked"
  or "Not trusted" when lockdown refuses. Polled through usbmux (cheap) every few seconds.
- **iTunes pill:** green "iTunes open", gray "iTunes closed", amber "iTunes starting" (process up, COM not answering yet).
- **Right side:** busy text while a job runs, "Last snapshot MM/DD/YYYY h:mm AM", today's date.
