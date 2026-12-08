using Rewound.Core.Snapshots;
using Rewound.Core.Storage;
using Rewound.Tests.Fixtures;

namespace Rewound.Tests;

public class ScheduleTests
{
    static SnapshotRow Snap(int year, int month, int day, string kind = SnapshotKinds.Manual, int hour = 12) =>
        new(0, new DateTimeOffset(new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Local)), SnapshotSources.Both, null, kind, null);

    static DateTime At(int year, int month, int day, int hour = 9) => new(year, month, day, hour, 0, 0, DateTimeKind.Local);

    [Fact]
    public void An_automatic_snapshot_is_due_once_a_day()
    {
        Assert.Equal(SnapshotKinds.Auto, Schedule.AutomaticKind(At(2026, 6, 10), [Snap(2026, 6, 9)]));
        Assert.Null(Schedule.AutomaticKind(At(2026, 6, 10, 23), [Snap(2026, 6, 10, hour: 0)]));
        Assert.Equal(SnapshotKinds.Auto, Schedule.AutomaticKind(At(2026, 6, 10), []));
    }

    [Fact]
    public void The_first_snapshot_in_the_first_week_of_January_is_the_start_of_year_one()
    {
        Assert.Equal(SnapshotKinds.StartOfYear, Schedule.AutomaticKind(At(2027, 1, 3), [Snap(2026, 12, 20)]));
        Assert.Equal(SnapshotKinds.Auto, Schedule.AutomaticKind(At(2027, 1, 3), [Snap(2027, 1, 1, SnapshotKinds.StartOfYear)]));
        Assert.Equal(SnapshotKinds.Auto, Schedule.AutomaticKind(At(2027, 1, 8), [Snap(2026, 12, 20)]));
    }

    [Fact]
    public void The_start_of_year_reminder_comes_in_the_first_week_until_there_is_a_snapshot()
    {
        var on = new ScheduleSettings();
        Assert.Equal(Reminder.StartOfYear, Schedule.DueReminder(At(2027, 1, 1), [Snap(2026, 12, 6)], on));
        Assert.Null(Schedule.DueReminder(At(2027, 1, 2), [Snap(2026, 12, 6), Snap(2027, 1, 1)], on));
        Assert.Null(Schedule.DueReminder(At(2027, 1, 2), [Snap(2026, 12, 6)], on with { RemindedStartOfYear = 2027 }));
        Assert.Null(Schedule.DueReminder(At(2027, 1, 2), [Snap(2026, 12, 6)], on with { StartOfYearReminder = false }));
        Assert.Null(Schedule.DueReminder(At(2027, 1, 8), [Snap(2026, 12, 6)], on));
    }

    [Fact]
    public void The_rewind_reminder_comes_once_from_the_chosen_month_when_the_year_has_snapshots()
    {
        var on = new ScheduleSettings();
        SnapshotRow[] snaps = [Snap(2026, 1, 2), Snap(2026, 11, 20)];
        Assert.Null(Schedule.DueReminder(At(2026, 11, 30), snaps, on));
        Assert.Equal(Reminder.Rewind, Schedule.DueReminder(At(2026, 12, 1), snaps, on));
        Assert.Null(Schedule.DueReminder(At(2026, 12, 15), snaps, on with { RemindedRewind = 2026 }));
        Assert.Equal(Reminder.Rewind, Schedule.DueReminder(At(2026, 11, 30), snaps, on with { RewindReminderMonth = 11 }));
        Assert.Null(Schedule.DueReminder(At(2026, 12, 1), snaps, on with { RewindReminderMonth = 0 }));
        Assert.Null(Schedule.DueReminder(At(2026, 12, 1), [Snap(2025, 12, 30)], on));
    }

    [Fact]
    public void Schedule_settings_are_saved_in_the_profile()
    {
        using var tmp = new TempFolder();
        using var store = RewoundStore.Open(tmp.Sub("data"));
        Assert.Equal(new ScheduleSettings(), ProfileSettings.Schedule(store));

        ProfileSettings.SetAutoSnapshots(store, false);
        ProfileSettings.SetStartOfYearReminder(store, false);
        ProfileSettings.SetRewindReminderMonth(store, 0);
        ProfileSettings.SetReminded(store, Reminder.Rewind, 2026);
        var s = ProfileSettings.Schedule(store);
        Assert.False(s.AutoSnapshots);
        Assert.False(s.StartOfYearReminder);
        Assert.Equal(0, s.RewindReminderMonth);
        Assert.Equal(2026, s.RemindedRewind);
        Assert.Equal(0, s.RemindedStartOfYear);
    }
}
