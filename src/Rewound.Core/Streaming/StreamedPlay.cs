namespace Rewound.Core.Streaming;

/// <summary>One song streamed once: when it ended, and how long it was listened to.</summary>
public sealed record StreamedPlay(DateTimeOffset At, string Title, string Artist, string? Album, long Ms)
{
    /// <summary>A stream counts as a play from 30 seconds on, as Spotify counts them. Minutes count all listening.</summary>
    public const int MinMs = 30_000;

    public bool Counts => Ms >= MinMs;
    public double Minutes => Ms / 60000.0;
}
