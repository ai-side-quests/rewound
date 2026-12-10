namespace Rewound.Core.Health;

/// <summary>An MPEG audio frame's format. Version is 1, 2 or 25 (MPEG-2.5); Layer is 1–3.</summary>
public sealed record Mp3Format(int Version, int Layer, int SampleRate)
{
    public override string ToString() =>
        $"MPEG-{(Version == 25 ? "2.5" : Version.ToString())} Layer {new[] { "", "I", "II", "III" }[Layer]}, {SampleRate / 1000.0:0.##} kHz";
}

/// <summary>
/// What sits between an MP3's ID3v2 tag and its audio. <see cref="DataStart"/> is the first byte after the tag (and any
/// zero padding); <see cref="StreamStart"/> is where the first consistent run of frames begins, or null if none was found.
/// </summary>
public sealed record Mp3Inspection(long TagEnd, long DataStart, long? StreamStart, Mp3Format? StreamFormat, Mp3Format? JunkFormat)
{
    /// <summary>Bytes between the tag and the real audio.</summary>
    public long JunkBytes => StreamStart is long s ? s - DataStart : 0;

    /// <summary>
    /// Damaged: the junk starts with what parses as a frame of a different MPEG version or sample rate than the real
    /// stream, so players lock onto the bogus format and refuse the file (NOTES §5). A broken frame of the same format,
    /// or a second ID3 tag, is something players skip, so it doesn't count.
    /// </summary>
    public bool IsDamaged => JunkBytes > 0 && JunkFormat is { } j && StreamFormat is { } s
                             && (j.Version != s.Version || j.SampleRate != s.SampleRate);
}

/// <summary>
/// Finds junk bytes between an MP3's ID3v2 tag and its first real audio frame (SPEC §10). Read only: it never changes the file.
/// </summary>
public static class Mp3Inspector
{
    /// <summary>How much audio to search, from the end of the tag.</summary>
    public const int Window = 512 * 1024;

    /// <summary>Frames in a row, all the same format, that mark the real stream.</summary>
    const int RunLength = 8;

    static readonly int[][] Bitrates =
    [
        [32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448],   // MPEG-1 Layer I
        [32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384],      // MPEG-1 Layer II
        [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320],       // MPEG-1 Layer III
        [32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256],      // MPEG-2/2.5 Layer I
        [8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160],           // MPEG-2/2.5 Layer II and III
    ];

    public static Mp3Inspection Inspect(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[10];
        int n = f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        long tagEnd = TagEnd(head.AsSpan(0, n));
        if (tagEnd > f.Length) tagEnd = f.Length;
        f.Position = tagEnd;
        var window = new byte[(int)Math.Min(Window, f.Length - tagEnd)];
        int read = f.ReadAtLeast(window, window.Length, throwOnEndOfStream: false);
        return Inspect(window.AsSpan(0, read), tagEnd);
    }

    /// <summary>Inspects a whole file already in memory.</summary>
    public static Mp3Inspection Inspect(ReadOnlySpan<byte> file)
    {
        long tagEnd = Math.Min(TagEnd(file), file.Length);
        var rest = file[(int)tagEnd..];
        return Inspect(rest[..Math.Min(rest.Length, Window)], tagEnd);
    }

    /// <summary>The end of the ID3v2 tag at the start of the file (0 if there isn't one).</summary>
    public static long TagEnd(ReadOnlySpan<byte> head)
    {
        if (head.Length < 10 || head[0] != 'I' || head[1] != 'D' || head[2] != '3') return 0;
        long size = (head[6] & 0x7F) << 21 | (head[7] & 0x7F) << 14 | (head[8] & 0x7F) << 7 | (head[9] & 0x7F);
        return 10 + size + ((head[5] & 0x10) != 0 ? 10 : 0);
    }

    static Mp3Inspection Inspect(ReadOnlySpan<byte> b, long tagEnd)
    {
        int first = 0;
        while (first < b.Length && b[first] == 0) first++;
        for (int i = first; i + 4 <= b.Length; i++)
        {
            if (b[i] != 0xFF || !IsRun(b, i)) continue;
            var stream = Frame(b, i)!.Value.Format;
            var junk = i > first ? Frame(b, first)?.Format : null;
            return new Mp3Inspection(tagEnd, tagEnd + first, tagEnd + i, stream, junk);
        }
        return new Mp3Inspection(tagEnd, tagEnd + first, null, null, null);
    }

    static bool IsRun(ReadOnlySpan<byte> b, int at)
    {
        if (Frame(b, at) is not { } f) return false;
        int j = at;
        for (int k = 0; k < RunLength; k++)
        {
            if (Frame(b, j) is not { } g || g.Format != f.Format) return false;
            j += g.Length;
        }
        return true;
    }

    /// <summary>The frame header at <paramref name="i"/>, or null if it isn't a valid one.</summary>
    static (Mp3Format Format, int Length)? Frame(ReadOnlySpan<byte> b, int i)
    {
        if (i < 0 || i + 4 > b.Length || b[i] != 0xFF || (b[i + 1] & 0xE0) != 0xE0) return null;
        int ver = (b[i + 1] >> 3) & 3, layerBits = (b[i + 1] >> 1) & 3;
        int bri = (b[i + 2] >> 4) & 15, sri = (b[i + 2] >> 2) & 3, pad = (b[i + 2] >> 1) & 1;
        if (ver == 1 || layerBits == 0 || bri is 0 or 15 || sri == 3) return null;

        int version = ver switch { 3 => 1, 2 => 2, _ => 25 };
        int layer = 4 - layerBits;   // bits 3, 2, 1 are Layer I, II, III
        int sampleRate = new[] { 44100, 48000, 32000 }[sri] / (version == 1 ? 1 : version == 2 ? 2 : 4);
        int table = version == 1 ? layer - 1 : layer == 1 ? 3 : 4;
        int bitrate = Bitrates[table][bri - 1] * 1000;
        int length = layer == 1 ? (12 * bitrate / sampleRate + pad) * 4
                   : layer == 3 && version != 1 ? 72 * bitrate / sampleRate + pad
                   : 144 * bitrate / sampleRate + pad;
        return length > 4 ? (new Mp3Format(version, layer, sampleRate), length) : null;
    }
}
