using Rewound.Core.Counting;

namespace Rewound.Core.Storage;

/// <summary>The profile's settings kept in its database (SPEC §11), by name.</summary>
public static class ProfileSettings
{
    public const string NameKey = "profile_name";
    public const string CountSourceKey = "count_source";

    public static string? Name(RewoundStore store) => store.GetSetting(NameKey);

    public static void SetName(RewoundStore store, string? name) =>
        store.SetSetting(NameKey, string.IsNullOrWhiteSpace(name) ? null : name.Trim());

    public static CountSource CountSource(RewoundStore store) => store.GetSetting(CountSourceKey) switch
    {
        "phone" => Counting.CountSource.PhoneOnly,
        "itunes" => Counting.CountSource.ITunesOnly,
        _ => Counting.CountSource.Max,
    };

    public static void SetCountSource(RewoundStore store, CountSource source) => store.SetSetting(CountSourceKey, source switch
    {
        Counting.CountSource.PhoneOnly => "phone",
        Counting.CountSource.ITunesOnly => "itunes",
        _ => "max",
    });
}
