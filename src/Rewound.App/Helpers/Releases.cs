namespace Rewound.App.Helpers;

public sealed record Release(string Version, DateOnly Date, string Title, IReadOnlyList<string> Changes);

/// <summary>What changed in each version, newest first. The newest one's version must match &lt;Version&gt; in the csproj.</summary>
public static class Releases
{
    public static IReadOnlyList<Release> All { get; } =
    [
        new("0.13.0", new DateOnly(2026, 12, 30), "Your Spotify listening counts too",
        [
            "If you also listen on Spotify, those plays can now count together with your library in your Rewind: minutes, plays, top songs, artists, albums and genres, and your months. The all-time view and your share file include them too, and the minutes page shows how much came from each.",
            "Settings has a new Music you stream card. Get your Spotify data opens the Spotify page where you ask for your history, and Add your Spotify data reads the zip Spotify sends you. Rewound never signs in to Spotify.",
            "Adding a newer download, or the same one twice, never counts a play twice. A song you have in your library and also stream is one song, with its plays added up.",
            "Leave out holiday songs keeps the Christmas, Halloween and other holiday songs you play on Spotify out of your stats. Rewound finds them by their titles and shows you which ones, since it can miss one or catch a wrong one. It's off until you turn it on.",
            "Most Obsessed, new discoveries, comebacks, most skipped and the Rewound playlists stay about your library. You can switch your Spotify history off or remove it any time.",
            "Fixed: the minutes on Home and in your Rewind could differ by 1.",
        ]),
        new("0.12.0", new DateOnly(2026, 12, 25), "Songs a sync took out",
        [
            "If you buy a song on your iPhone and add it to a playlist there, iTunes' next sync can take it out of the playlist again, because it hasn't matched the song to its own copy yet. Rewound now notices: the Playlists page lists those songs, and the snapshot that finds them says so.",
            "Put these songs back checks each one in iTunes first (a dry run), asks, then adds them to the end of the playlist in iTunes. Sync once more to get them on your iPhone. It only adds songs; nothing is taken out. If you removed one yourself, click Ignore.",
            "It works from your snapshots, so take one after adding the song and before syncing, and another after the sync. The first one also saves the song's plays: that sync sets them back to 0 on your iPhone.",
        ]),
        new("0.11.1", new DateOnly(2026, 12, 24), "Exact minutes",
        [
            "Fixed: minutes were about 0.2% low, and could go down a little between snapshots without any plays going missing. While iTunes is open it gives song lengths in whole seconds, rounded down; Rewound now uses the exact lengths from your iPhone. Your minutes correct themselves at your next snapshot.",
        ]),
        new("0.11.0", new DateOnly(2026, 12, 23), "All time",
        [
            "Rewind has a new All time view, next to the year: your total minutes, plays, and top songs, artists, albums and genres, by every play your iPhone and iTunes remember.",
            "It also shows when you found your music: how many songs and artists you added each year, the best find of each year, and the artists you met in it.",
            "If a whole library arrived on one day, as when it moves to another computer, its songs are left out of those discovery pages (and the page says so), since the day you really found them isn't known.",
            "Once Rewound has recorded more than one year, a Year by year page puts them side by side. Share and Save a copy work for all time too.",
            "In a narrow window, Refresh and Save a copy on the Rewind page shrink to their icons so nothing is cut off.",
        ]),
        new("0.10.0", new DateOnly(2026, 12, 23), "Snapshots over Wi-Fi",
        [
            "Snapshots work over Wi-Fi, automatic ones included: turn on \"Sync with this iPhone over Wi-Fi\" in iTunes, and your iPhone only has to be on the same network as this PC.",
            "An iPhone on Wi-Fi drops off for a moment now and then to save power. Rewound now waits for it to come back and tries again if a copy was cut off, instead of saying \"isn't connected\" and counting a failed try.",
            "The iPhone pill in the status bar stays put during those moments, and its tooltip says whether your iPhone is on the cable or on Wi-Fi. If it's on both, Rewound uses the cable.",
            "If your iPhone stops answering in the middle of a copy, Rewound gives up after a while instead of waiting forever, and doesn't keep the unfinished copy.",
            "Fixed: a song you bought again could top Most Obsessed with the plays of your old copy. Most Obsessed now counts only plays since you got the copy you have; the old plays still count in the all-time lists.",
            "Fixed: Library health could list songs you don't own as missing from your iPhone. They were leftovers from Apple Music that the iPhone keeps out of sight; Rewound now skips them.",
            "Opened as administrator, Rewound couldn't reach iTunes from the Microsoft Store and said it wasn't installed. It now opens itself again as a normal program.",
        ]),
        new("0.9.0", new DateOnly(2026, 12, 16), "Installer and updates",
        [
            "Rewound now comes as an installer (Rewound-Setup-0.9.0.exe on GitHub). It installs for everyone on the PC, into Program Files, and adds Rewound to the Start menu. Its last page can start Rewound in the system tray with Windows; that stays a choice each person makes for themselves.",
            "New versions install over the old one, and uninstalling (Settings > Apps) keeps your data folder and settings.",
            "Updates: when Rewound starts and once a day, it asks GitHub whether there's a newer version. Nothing about you, your PC or your music is sent. When there is one, a dot appears on Settings, and in the tray you get a notification.",
            "Settings has a new Updates card: Install update downloads the installer from GitHub, checks that it's the right file, then closes Rewound while it installs (Windows asks for permission first) and opens it again. There's also Check now, and a switch to stop checking automatically.",
        ]),
        new("0.8.0", new DateOnly(2026, 12, 13), "Friends",
        [
            "A new Friends page (Ctrl+6) compares your year with up to 9 friends. Save your share file and send it however you like; it holds only your highlights (totals, top 50s, genres, minutes by month), never your library or anything about your PC or iPhone.",
            "Add a friend's share file, or a friend's Spotify data: the zip (or folder) from Spotify's Download your data. Rewound reads it on this PC, counts a play at 30 seconds like Spotify, and turns it into the same highlights.",
            "Each friend gets a taste match (mostly your artists, partly your songs), the artists you both love, the songs you both play and each of your #1s. With 3 or more of you there's a group card too: a minutes leaderboard, the group anthem, the best match, the most unique taste and your shared favorites.",
            "Share on the Friends page makes images of all of it, for a story or a post, just like the Rewind's.",
            "Settings, Changelog and About moved to Ctrl+7, Ctrl+8 and Ctrl+9.",
            "If iTunes takes about 5 minutes to open because \"Sync with this iPhone over Wi-Fi\" is on and Apple's Bonjour service isn't installed, Library health (and the first-run checks) now say so, and how to fix it.",
        ]),
        new("0.7.0", new DateOnly(2026, 12, 13), "Share images, and leaving things out",
        [
            "Share your Rewind: the new Share button on the Rewind page makes images for a story (1080 × 1920) or a post (1080 × 1080): a summary, your top songs, top artists, top genres and your year by month. Copy one to paste it anywhere, or Save all to put every image, in both sizes, in your Pictures folder.",
            "Settings has a new card, Left out of your stats: leave a playlist (say, Christmas), an artist or a song out of your Rewind, its top lists, your Rewound playlists (at their next update) and anything you share. Type a few letters, click Leave out; click Bring back to undo.",
            "Nothing in iTunes or on your iPhone changes, and the plays are still saved, so bringing something back puts its plays right back in.",
            "While something is left out, the first page of your Rewind says what, so it's never a surprise.",
        ]),
        new("0.6.0", new DateOnly(2026, 12, 13), "Rewound playlists",
        [
            "A new Playlists page (Ctrl+5) turns your Rewind into real iTunes playlists in a \"Rewound\" folder: Top 50, Most Obsessed, Year by Month, New Discoveries, Comebacks, Forgotten Favorites and (if you switch it on) Most Skipped. iTunes' sync puts them on your iPhone.",
            "Update my playlists checks each one in iTunes first (a dry run), asks, then makes or refreshes them. Rewound only ever changes its own playlists; no other playlist, and no song in your library, is touched.",
            "Rename or delete one in iTunes and Rewound leaves it alone from then on, until you click Recreate. A How it works card on the page explains it all.",
            "In Rewound's first year, Top 50 mixes the songs you added this year with the older songs you still play, so your real favorites make it.",
            "Settings, Changelog and About moved to Ctrl+6, Ctrl+7 and Ctrl+8.",
        ]),
        new("0.5.0", new DateOnly(2026, 12, 13), "Plays iTunes can't see",
        [
            "Library health has a new card, Plays iTunes can't see: songs your iPhone has played more than iTunes knows, because the iPhone's copy isn't linked to the one in iTunes (bought on the phone, bought again, or added again), so iTunes' sync never brings their plays over.",
            "Raise these play counts… checks each song in iTunes first (a dry run), asks, then raises iTunes' counts to your iPhone's. Counts only go up, and songs whose plays Rewound didn't count are held back with the reason.",
            "Playlists: Rewound checked, and iTunes already carries playlist changes made on your iPhone into iTunes when it syncs, new playlists included. So Rewound leaves playlists to iTunes.",
        ]),
        new("0.4.0", new DateOnly(2026, 12, 9), "Library health",
        [
            "A new Library health page (Ctrl+4) checks your iTunes library, its music files and your iPhone's last copy. It finds damaged MP3s (junk before the music that makes players skip them), missing files, songs your iPhone has no file for, purchases that aren't downloaded, and songs missing an artist or genre, and says what to do about each.",
            "Checking only reads: nothing in iTunes, on your iPhone or in your files is changed. The last check's results stay on the page.",
            "Repair damaged MP3s: Rewound tries each repair first (a dry run), asks, then cuts the junk out without re-encoding. The file is replaced where it is, so iTunes keeps its plays and playlists, and the original is kept as a .bak.",
            "Plays that can't have happened aren't counted: if a song's count jumps by more plays than fit in the time since Rewound last saw it (a damaged file your iPhone \"plays\" instantly, over and over), the jump is left out and your Rewind says so.",
            "Settings, Changelog and About moved to Ctrl+5, Ctrl+6 and Ctrl+7.",
            "Fixed: when Windows updated .NET while Rewound was running, an empty error box opened every 30 seconds. Now the status bar says to restart Rewound, and an error box is never shown twice for the same problem or stacked on another one.",
        ]),
        new("0.3.0", new DateOnly(2026, 12, 7), "Tray mode",
        [
            "Rewound can wait in the notification area, starting with Windows: turn it on in Settings or at the end of setup. Closing the window leaves it there; right-click its icon to quit.",
            "A snapshot by itself when your iPhone connects, at most once a day. In the first week of January it's your start-of-year snapshot.",
            "Reminders: take your start-of-year snapshot in the first week of January, and your year is ready to rewind from the month you choose (December unless you change it). In the tray they're notifications; otherwise they wait for you on Home.",
            "Starting Rewound while it's already running brings up its window instead of a second copy.",
            "When your iPhone is plugged in but Apple's iPhone connection isn't running, the status bar says \"Can't reach iPhone\" and why. With iTunes from the Microsoft Store, that connection needs \"iTunes Mobile Device Helper\" turned on in Windows' startup apps (or iTunes opened once after a restart); setup and Settings point you there.",
            "Setup's \"Open Installed apps\" button now opens Windows Settings.",
        ]),
        new("0.2.0", new DateOnly(2026, 12, 6), "The Rewound window",
        [
            "A window to go with the command line: Home, Rewind, Snapshots, Settings, Changelog and About.",
            "Setup on first start: checks that iTunes is ready (and that Apple Music, Apple Devices or Apple TV aren't taking it over), your name and data folder, linking your iPhone, importing MyRewound data, and the first snapshot.",
            "Take a snapshot with a button, and watch it read your phone and iTunes.",
            "Your Rewind as story pages to flip through: minutes, top songs, artists, albums and genres, your year by month, discoveries, your most obsessed songs and more.",
            "Save a copy of your Rewind, or finalize the year so next year's Rewind compares with it.",
            "The status bar shows whether your iPhone is connected, whether iTunes is open, and when the last snapshot was taken.",
            "Light, Dark and Follow Windows themes, plus six color themes: Laser Show, Stage Lights, Night Drive, Daydream, Vinyl and Cassette.",
        ]),
        new("0.1.0", new DateOnly(2026, 12, 6), "The engine and the command line",
        [
            "Reads your iPhone's music library over USB (read only) and your iTunes library.",
            "Snapshots of every song's play count, and plays counted between them, including phone resets and new phones.",
            "Your year's Rewind: top songs, artists, albums and genres, your year by month, discoveries, most obsessed and more.",
            "Imports your data from the MyRewound prototype, which is only read.",
        ]),
    ];

    public static Release Newest => All[0];
}
