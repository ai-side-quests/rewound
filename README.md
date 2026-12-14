# Rewound

*Your year in music, from your own iPhone and iTunes library.*

Rewound is a small Windows app for people who own their music. It tracks iPhone and iTunes play counts
over time and turns them into a year-in-review recap, like Spotify Wrapped but without the Spotify.
It also turns your year into real playlists on your phone, finds what keeps songs from playing or being
counted, and lets friends compare their years, including friends who use Spotify.

> **Status:** early development. Nothing to install yet.

## What it will do

- **Rewind your year:** minutes listened, top songs, artists, albums and genres, your year month by month,
  new discoveries, your most "obsessed" songs, and more.
- **Rewound playlists:** your Top 50, Most Obsessed, Year by Month and other recaps as real playlists in a
  "Rewound" folder in iTunes, which its sync puts on your phone.
- **Library health:** finds missing files, songs that only exist in the cloud, and damaged MP3s, and raises
  iTunes play counts for songs whose iPhone plays iTunes can't see.
- **Playlists you make on your iPhone** already come back to iTunes when it syncs, so Rewound leaves those to
  iTunes.
- **Compare with friends:** share a small highlights file, or import a friend's Spotify data download.

## Requirements

- Windows 10 or 11 (64-bit)
- **iTunes for Windows**, installed from [apple.com](https://www.apple.com/itunes/download/win64), not the
  Microsoft Store. The Store apps Apple Music, Apple Devices and Apple TV stop iTunes from managing music,
  so Rewound works only with iTunes.
- An iPhone you sync with iTunes (by cable or Wi-Fi)

## Privacy

Everything stays on your PC. Rewound has no server, account or uploads. It only **reads** from your
iPhone and never writes to it. Changes to iTunes (play counts, playlists) are always shown to you first.
A share file you send a friend holds only your highlights (totals, top lists, minutes by month): no
library, file paths or device details. A friend's Spotify data is read on your PC and only its highlights are kept.

## Development

See [SPEC.md](SPEC.md) for the design and [NOTES.md](NOTES.md) for what was learned building the
prototype.

Built with C# and .NET 10. You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build
dotnet test
```

## License

[MIT](LICENSE)
