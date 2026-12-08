using Rewound.Core.Storage;

namespace Rewound.Core.Snapshots;

public enum Reminder { StartOfYear, Rewind }

/// <summary>
/// The profile's choices for snapshots and reminders (SPEC §5, §11), and the years a reminder was already given.
/// </summary>
public sealed record ScheduleSettings
{
    /// <summary>Take a snapshot when the linked phone connects, at most once a day.</summary>
    public bool AutoSnapshots { get; init; } = true;
    /// <summary>In the first week of January, remind to take the start-of-year snapshot if there isn't one.</summary>
    public bool StartOfYearReminder { get; init; } = true;
    /// <summary>From this month on (1–12), say the year is ready to rewind. 0: never.</summary>
    public int RewindReminderMonth { get; init; } = 12;
    /// <summary>The year the start-of-year reminder was last given (0: never).</summary>
    public int RemindedStartOfYear { get; init; }
    /// <summary>The year the "ready to rewind" reminder was last given (0: never).</summary>
    public int RemindedRewind { get; init; }
}

/// <summary>When an automatic snapshot or a reminder is due. Pure rules, so they can be tested with any date.</summary>
public static class Schedule
{
    /// <summary>January 1–7: when the start-of-year snapshot is taken.</summary>
    public static bool IsStartOfYearWeek(DateTime now) => now.Month == 1 && now.Day <= 7;

    /// <summary>
    /// The kind of automatic snapshot to take now, or null when none is due: one was already taken today. In the
    /// first week of January, the year's first snapshot is its start-of-year snapshot.
    /// </summary>
    public static string? AutomaticKind(DateTime now, IEnumerable<SnapshotRow> snapshots)
    {
        var taken = Taken(snapshots);
        if (taken.Any(t => t.Date == now.Date)) return null;
        return IsStartOfYearWeek(now) && !taken.Any(t => t.Year == now.Year) ? SnapshotKinds.StartOfYear : SnapshotKinds.Auto;
    }

    /// <summary>The reminder to give now, if any. Each is given once a year.</summary>
    public static Reminder? DueReminder(DateTime now, IEnumerable<SnapshotRow> snapshots, ScheduleSettings settings)
    {
        var taken = Taken(snapshots);
        bool thisYear = taken.Any(t => t.Year == now.Year);
        if (settings.StartOfYearReminder && IsStartOfYearWeek(now) && settings.RemindedStartOfYear != now.Year && !thisYear)
            return Reminder.StartOfYear;
        if (settings.RewindReminderMonth is >= 1 and <= 12 && now.Month >= settings.RewindReminderMonth
            && settings.RemindedRewind != now.Year && thisYear)
            return Reminder.Rewind;
        return null;
    }

    /// <summary>When the snapshots were taken, in local time. Imported ones count: they were taken on those dates.</summary>
    static List<DateTime> Taken(IEnumerable<SnapshotRow> snapshots) => [.. snapshots.Select(s => s.TakenAt.LocalDateTime)];
}
