namespace Rewound.App.Helpers;

public sealed record Release(string Version, DateOnly Date, string Title, IReadOnlyList<string> Changes);

/// <summary>What changed in each version, newest first. The newest one's version must match &lt;Version&gt; in the csproj.</summary>
public static class Releases
{
    public static IReadOnlyList<Release> All { get; } =
    [
        new("0.2.0", new DateOnly(2026, 12, 6), "The Rewound window",
        [
            "A window to go with the command line: Home, Rewind, Snapshots, Settings, Changelog and About.",
            "Setup on first start: checks that iTunes is ready (and that Apple Music, Apple Devices or Apple TV aren't taking it over), your name and data folder, linking your iPhone, importing MyWrapped data, and the first snapshot.",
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
            "Imports your data from the MyWrapped prototype, which is only read.",
        ]),
    ];

    public static Release Newest => All[0];
}
