using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Storage;
using Rewound.Core.Streaming;

namespace Rewound.App.ViewModels;

/// <summary>
/// Settings → Music you stream (SPEC §6, §11): the user's own Spotify history, from Spotify's data download, counted
/// with the library's plays. Get it, add it, switch it off or remove it.
/// </summary>
public sealed partial class StreamingEditor(Profile profile, Dialogs dialogs) : ObservableObject
{
    bool _loading;

    [ObservableProperty] public partial bool IsOn { get; set; } = true;
    [ObservableProperty] public partial bool LeaveOutHolidays { get; set; }
    /// <summary>How many holiday songs were found, and which ones, shown on request: it goes by titles, so they're worth a look.</summary>
    [ObservableProperty] public partial string HolidayText { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasHolidays))] public partial string HolidaySongs { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HolidaysLinkText))] public partial bool ShowHolidays { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasData))] public partial string StatusText { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddZipCommand), nameof(AddFolderCommand), nameof(RemoveCommand))]
    public partial bool IsBusy { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial string MessageTone { get; set; } = "good";

    public bool HasData => StatusText.Length > 0;
    public bool HasHolidays => HolidaySongs.Length > 0;
    public string HolidaysLinkText => ShowHolidays ? "Hide them" : "See which ones";
    public bool HasMessage => Message.Length > 0;

    /// <summary>Reads what has been added (in the background).</summary>
    public async Task Load()
    {
        try
        {
            var (on, leaveOut, holidays, spotify) = !profile.Exists ? (true, false, [], null) : await Task.Run(() =>
            {
                using var store = profile.Open();
                return (StreamingHistory.IsOn(store), StreamingHistory.LeavesOutHolidays(store), StreamingHistory.FoundHolidays(store),
                    store.StreamedServices().FirstOrDefault(s => s.Service == StreamingHistory.Spotify));
            });
            _loading = true;
            IsOn = on;
            LeaveOutHolidays = leaveOut;
            _loading = false;
            int plays = holidays.Sum(h => h.Plays);
            HolidayText = holidays.Count == 0 ? "None found in your history." : $"Found in your history: {plays:N0} {(plays == 1 ? "play" : "plays")} of {holidays.Count:N0} {(holidays.Count == 1 ? "song" : "songs")}.";
            HolidaySongs = string.Join("  ·  ", holidays.Select(h => $"{h.Title} ({h.Artist})"));
            if (holidays.Count == 0) ShowHolidays = false;
            StatusText = spotify is null ? "" :
                $"{spotify.Plays:N0} plays, {spotify.Ms / 60000.0:N0} minutes, from {spotify.First.LocalDateTime:MM/dd/yyyy} to {spotify.Last.LocalDateTime:MM/dd/yyyy}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Couldn't read the streaming history.", e);
            StatusText = "";
        }
    }

    partial void OnIsOnChanged(bool value)
    {
        if (_loading) return;
        Message = "";
        _ = Change(store => StreamingHistory.SetOn(store, value));
    }

    partial void OnLeaveOutHolidaysChanged(bool value)
    {
        if (_loading) return;
        Message = "";
        _ = Change(store => StreamingHistory.SetLeaveOutHolidays(store, value));
    }

    [RelayCommand] void ToggleHolidays() => ShowHolidays = !ShowHolidays;

    [RelayCommand] static void GetData() => Shell.Open(StreamingHistory.SpotifyDownloadPage);

    [RelayCommand(CanExecute = nameof(NotBusy))]
    async Task AddZip()
    {
        var dialog = new OpenFileDialog { Title = "Add your Spotify data (the zip from Spotify)", Filter = "Spotify data download (*.zip)|*.zip", Multiselect = true };
        if (dialog.ShowDialog() == true) await Add(dialog.FileNames);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    async Task AddFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Add your Spotify data (the folder the zip unzips to)" };
        if (dialog.ShowDialog() == true) await Add([dialog.FolderName]);
    }

    async Task Add(IReadOnlyList<string> paths)
    {
        IsBusy = true;
        Message = "";
        try
        {
            var texts = new List<string>();
            foreach (string path in paths)
            {
                var (result, finalized, on) = await Task.Run(() =>
                {
                    using var store = profile.Open();
                    var added = StreamingHistory.AddSpotify(store, path);
                    var years = Enumerable.Range(added.From.LocalDateTime.Year, added.To.LocalDateTime.Year - added.From.LocalDateTime.Year + 1)
                        .Where(y => store.FinalizedReport(y) != null).ToList();
                    return (added, years, StreamingHistory.IsOn(store));
                });
                AppLog.Info($"Added a Spotify download: {result.Added} streams, {result.Plays} plays{(result.Detailed ? ", extended history" : "")}.");
                texts.Add(Describe(result, finalized, on));
            }
            Say(string.Join("\n\n", texts), "good");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                      or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Adding a Spotify download failed.", e);
            Say(e.Message, "bad");
        }
        finally { IsBusy = false; }
        await Load();
    }

    static string Describe(StreamingImport r, List<int> finalized, bool on)
    {
        if (r.Added == 0) return "There's nothing new in that download: the extended history you added before covers all of it.";
        string text = $"Added {r.Plays:N0} Spotify plays, from {r.From.LocalDateTime:MM/dd/yyyy} to {r.To.LocalDateTime:MM/dd/yyyy}. " +
                      (on ? "They count in your Rewind now." : "Turn on \"Count it in my Rewind\" to see them there.");
        if (!r.Detailed) text += " This was the account data, which goes back about a year. When the extended history comes, add it too: it takes this one's place where they overlap.";
        if (on && finalized.Count > 0)
            text += $" You finalized {string.Join(" and ", finalized)} before this, so finalize {(finalized.Count == 1 ? "it" : "them")} again on the Rewind page to compare next year with the new numbers.";
        return text;
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    async Task Remove()
    {
        if (!await dialogs.Ask("Remove your Spotify history?",
                "Your Rewind goes back to your library only. Your Spotify account and the file you downloaded aren't touched, so you can add it again.", "Remove", danger: true))
            return;
        if (await Change(store => StreamingHistory.Remove(store, StreamingHistory.Spotify))) Say("Your Spotify history is removed from Rewound.", "good");
        await Load();
    }

    bool NotBusy() => !IsBusy;

    async Task<bool> Change(Action<RewoundStore> edit)
    {
        try
        {
            await Task.Run(() => { using var store = profile.Open(); edit(store); });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Couldn't change the streaming history.", e);
            Say($"Couldn't save that: {e.Message}", "bad");
            return false;
        }
    }

    [RelayCommand] void DismissMessage() => Message = "";

    void Say(string text, string tone)
    {
        MessageTone = tone;
        Message = text;
    }
}
