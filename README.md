# Rewound

*Your year in music, from your own iPhone and iTunes library.*

Rewound is a small Windows app for people who own their music. It tracks iPhone and iTunes play counts
over time and turns them into a year-in-review recap, like Spotify Wrapped but without the Spotify.
It also turns your year into real playlists on your phone, finds what keeps songs from playing or being
counted, and lets friends compare their years, including friends who use Spotify.

> **Status:** in development, and usable. Get the installer from the [latest release](https://github.com/ai-side-quests/rewound/releases/latest).

## What it does

- **Rewind your year:** minutes listened, top songs, artists, albums and genres, your year month by month,
  new discoveries, your most "obsessed" songs, and more.
- **All time:** your top music by every play your iPhone and iTunes remember, and what you found each year.
- **Spotify too:** if you also stream, add your own Spotify data download and it counts together with your library.
- **Rewound playlists:** your Top 50, Most Obsessed, Year by Month and other recaps as real playlists in a
  "Rewound" folder in iTunes, which its sync puts on your phone.
- **Library health:** finds missing files, songs that only exist in the cloud, and damaged MP3s, and raises
  iTunes play counts for songs whose iPhone plays iTunes can't see.
- **Playlists you make on your iPhone** already come back to iTunes when it syncs, so Rewound leaves those to
  iTunes. The exception is songs you bought on the iPhone: a sync can drop them from a playlist, so Rewound spots
  that and offers to put them back.
- **Compare with friends:** share a small highlights file, or import a friend's Spotify data download.

## Requirements

- Windows 10 or 11 (64-bit)
- **iTunes for Windows**, from [apple.com](https://www.apple.com/itunes/download/win64) or the Microsoft
  Store. Don't install Apple's newer Store apps (Apple Music, Apple Devices, Apple TV): while they're
  installed, iTunes only manages podcasts and audiobooks, and Rewound needs iTunes to manage your music.
- An iPhone you sync with iTunes (by cable or Wi-Fi)

## Install

1. Download `Rewound-Setup-x.y.z.exe` from the [latest release](https://github.com/ai-side-quests/rewound/releases/latest).
2. Run it. It installs for everyone on the PC into `Program Files\Rewound` (Windows asks for permission), adds
   Rewound to the Start menu, and can start Rewound in the system tray with Windows. Starting with Windows is
   per person: each person turns it on or off for themselves.
3. **Windows SmartScreen** may say "Windows protected your PC", because the installer isn't code-signed
   (signing costs money every year). Click **More info**, then **Run anyway**.

Rewound tells you when there's a new version (a dot on Settings, and a notification when it's in the tray).
Click **Install update** in Settings > Updates: it downloads the installer from this repository's releases,
closes Rewound while it installs, and opens it again.

New versions install over the old one. Uninstall from Settings > Apps > Installed apps; your data
(`Documents\Rewound`) and settings are kept.

## Privacy

Everything stays on your PC. Rewound has no server, account or uploads. It only **reads** from your
iPhone and never writes to it. Changes to iTunes (play counts, playlists) are always shown to you first.
A share file you send a friend holds only your highlights (totals, top lists, minutes by month): no
library, file paths or device details. A friend's Spotify data is read on your PC and only its highlights are kept. Your own Spotify history, if you add it,
is stored with your other Rewound data on your PC, and Rewound never signs in to Spotify.
The one thing Rewound asks the internet is whether there's a new version: once at start and once a day, it
reads this repository's latest release on GitHub, sending nothing about you. Turn it off in Settings > Updates.

## Development

See [SPEC.md](SPEC.md) for the design and [NOTES.md](NOTES.md) for what was learned building the
prototype.

Built with C# and .NET 10. You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build
dotnet test
```

To build the installer you also need [Inno Setup 6](https://jrsoftware.org/isinfo.php)
(`winget install JRSoftware.InnoSetup`). Then `installer\build.ps1` publishes the app and writes
`installer\Output\Rewound-Setup-<version>.exe`.

Releases are built by GitHub Actions ([release.yml](.github/workflows/release.yml)) when a `vX.Y.Z` tag
matching the app's version is pushed.

## License

[MIT](LICENSE)
