namespace Rewound.Core.Text;

/// <summary>Date helpers for Apple's formats.</summary>
public static class AppleTime
{
    static readonly DateTimeOffset AppleEpoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Phone dates are seconds since 2001-01-01 UTC, but some columns hold Unix seconds; values above 1.2e9 are taken
    /// as Unix time (NOTES §3). Zero, negative and out-of-range values mean "no date".
    /// </summary>
    public static DateTimeOffset? FromPhone(double? seconds)
    {
        if (seconds is not > 0 || double.IsNaN(seconds.Value)) return null;
        var d = seconds.Value > 1.2e9
            ? DateTimeOffset.UnixEpoch.AddSeconds(seconds.Value)
            : AppleEpoch.AddSeconds(seconds.Value);
        return d.Year is >= 2000 and <= 2100 ? d : null;
    }

    /// <summary>iTunes COM returns local DateTimes, with 12/30/1899 (OLE zero) for "never".</summary>
    public static DateTimeOffset? FromCom(DateTime value) =>
        value.Year < 1980 ? null : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local));

    /// <summary>Round-trip text form used in the database (always UTC).</summary>
    public static string ToDb(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    public static string? ToDb(DateTimeOffset? value) => value is { } v ? ToDb(v) : null;

    public static DateTimeOffset? FromDb(object? value) => value switch
    {
        null or DBNull => null,
        string s when s.Length > 0 => DateTimeOffset.Parse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal),
        _ => null,
    };

    /// <summary>The earlier of two optional dates.</summary>
    public static DateTimeOffset? Earliest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a < b ? a : b);

    /// <summary>The later of two optional dates.</summary>
    public static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);

    /// <summary>A 64-bit persistent ID as 16 upper-case hex digits (signed values are masked, NOTES §3).</summary>
    public static string Hex(long id) => unchecked((ulong)id).ToString("X16");
}
