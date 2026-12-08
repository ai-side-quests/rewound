using Rewound.Core.Counting;
using Rewound.Core.Snapshots;

namespace Rewound.Core.Storage;

/// <summary>The profile's settings kept in its database (SPEC §11), by name.</summary>
public static class ProfileSettings
{
    public const string NameKey = "profile_name";
    public const string CountSourceKey = "count_source";
    public const string AutoSnapshotsKey = "auto_snapshots";
    public const string StartOfYearReminderKey = "start_of_year_reminder";
    public const string RewindReminderMonthKey = "rewind_reminder_month";
    public const string RemindedStartOfYearKey = "reminded_start_of_year";
    public const string RemindedRewindKey = "reminded_rewind";
    /// <summary>The year Home's "ready to rewind" banner was dismissed.</summary>
    public const string RewindBannerDismissedKey = "rewind_banner_dismissed";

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

    public static ScheduleSettings Schedule(RewoundStore store)
    {
        var defaults = new ScheduleSettings();
        return new ScheduleSettings
        {
            AutoSnapshots = store.GetSetting(AutoSnapshotsKey) != "off",
            StartOfYearReminder = store.GetSetting(StartOfYearReminderKey) != "off",
            RewindReminderMonth = Int(store, RewindReminderMonthKey) is int m and >= 0 and <= 12 ? m : defaults.RewindReminderMonth,
            RemindedStartOfYear = Int(store, RemindedStartOfYearKey) ?? 0,
            RemindedRewind = Int(store, RemindedRewindKey) ?? 0,
        };
    }

    public static void SetAutoSnapshots(RewoundStore store, bool on) => store.SetSetting(AutoSnapshotsKey, on ? "on" : "off");
    public static void SetStartOfYearReminder(RewoundStore store, bool on) => store.SetSetting(StartOfYearReminderKey, on ? "on" : "off");
    public static void SetRewindReminderMonth(RewoundStore store, int month) =>
        store.SetSetting(RewindReminderMonthKey, Math.Clamp(month, 0, 12).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Notes that <paramref name="reminder"/> was given this year, so it isn't given again until next year.</summary>
    public static void SetReminded(RewoundStore store, Reminder reminder, int year) =>
        store.SetSetting(reminder == Reminder.StartOfYear ? RemindedStartOfYearKey : RemindedRewindKey,
            year.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static int? Int(RewoundStore store, string key) =>
        int.TryParse(store.GetSetting(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? v : null;
}
