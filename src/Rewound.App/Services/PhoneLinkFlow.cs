using Rewound.Core.Diagnostics;
using Rewound.Core.Snapshots;

namespace Rewound.App.Services;

/// <summary>What linking a phone came to: a sentence to show, its tone, and whether a phone is now linked.</summary>
public sealed record LinkAnswer(string Text, string Tone, bool Linked);

/// <summary>
/// "This is my phone", shared by Settings and setup: find the connected iPhone, link it, and when another phone is
/// already linked, ask whether this one replaces it. Reads the phone; never pairs or writes to it.
/// </summary>
public static class PhoneLinkFlow
{
    public static async Task<LinkAnswer> Run(Profile profile, Dialogs dialogs)
    {
        try
        {
            var phones = await Task.Run(() => { using var store = profile.Open(); return PhoneLinker.Connected(store); });
            var phone = phones.FirstOrDefault();
            if (phone is null) return new("No iPhone is connected. Plug it in with a cable, unlock it, and try again.", "warn", false);
            if (phone.Name is null) return new("The iPhone is locked or hasn't trusted this PC. Unlock it, tap Trust if it asks, and try again.", "warn", false);

            var result = await Task.Run(() => { using var store = profile.Open(); return PhoneLinker.Link(store, phone); });
            if (result.Outcome == LinkOutcome.OtherPhoneLinked)
            {
                bool replace = await dialogs.Ask("Is this a new phone?",
                    $"{result.Message}\n\nIf \"{phone.Name}\" replaces it, Rewound links it and carries your history on; the old phone stays in the list as replaced.",
                    "Link as my new phone");
                if (!replace) return new("Nothing changed: the phone that was linked still is.", "info", false);
                result = await Task.Run(() => { using var store = profile.Open(); return PhoneLinker.Link(store, phone, newPhone: true); });
            }
            return new(result.Message, result.Outcome == LinkOutcome.AlreadyLinked ? "info" : "good", true);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Linking a phone failed.", e);
            return new(e.Message, "bad", false);
        }
    }
}
