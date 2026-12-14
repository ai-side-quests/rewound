using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Rewound.App.Helpers;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Friends;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>A friend's year in the list: who, where it came from, a line about it, and Remove.</summary>
public sealed partial class FriendItem(Friend friend, Func<FriendItem, Task> remove) : ObservableObject
{
    public Friend Friend { get; } = friend;
    public string Name => Friend.File.Name;
    public string SourceText => Friend.File.Source == ShareSources.Spotify ? "Spotify" : "Rewound";
    public string SourceTone => Friend.File.Source == ShareSources.Spotify ? "good" : "info";
    public string Detail =>
        $"{Friend.File.Totals.Minutes:N0} minutes, {Friend.File.Totals.Plays:N0} plays" +
        (Friend.File.TopArtists.FirstOrDefault() is { } a ? $" · top artist {a.Name}" : "") +
        $" · added {Friend.Row.AddedAt.LocalDateTime:MM/dd/yyyy}";
    public string? Note => Friend.File.Source == ShareSources.Spotify ? null : Friend.File.Note;
    public bool HasNote => Note != null;

    [RelayCommand] Task Remove() => remove(this);
}

/// <summary>You and one friend, as the page shows it.</summary>
public sealed record PairItem(PairComparison Pair)
{
    public string Title => $"{Pair.A} and {Pair.B}";
    public string Match => $"{Pair.MatchPercent}%";
    public string Minutes => Pair.MoreListening is { } more
        ? $"{more} listened more: {Pair.MinutesA:N0} minutes against {Pair.MinutesB:N0}."
        : $"About the same listening: {Pair.MinutesA:N0} and {Pair.MinutesB:N0} minutes.";
    public string TopSongs => $"#1 songs: {Pair.TopSongA?.Title ?? "none"} ({Pair.A}), {Pair.TopSongB?.Title ?? "none"} ({Pair.B})";
    public string TopArtists => $"#1 artists: {Pair.TopArtistA?.Name ?? "none"} ({Pair.A}), {Pair.TopArtistB?.Name ?? "none"} ({Pair.B})";
    public string Shared => Pair.SharedArtists.Count == 0
        ? "No artists in common in your top 50s."
        : $"Both love: {string.Join(", ", Pair.SharedArtists.Take(8))}{(Pair.SharedArtists.Count > 8 ? $" and {Pair.SharedArtists.Count - 8} more" : "")}.";
    public string SharedSongs => Pair.SharedSongs.Count == 0 ? ""
        : $"Songs you both play: {string.Join(", ", Pair.SharedSongs.Take(5).Select(s => s.Title))}{(Pair.SharedSongs.Count > 5 ? $" and {Pair.SharedSongs.Count - 5} more" : "")}.";
    public bool HasSharedSongs => SharedSongs.Length > 0;
}

/// <summary>A row of the minutes leaderboard: rank, name, minutes and a bar.</summary>
public sealed record LeaderRow(int Rank, string Name, string Value, double Bar)
{
    public double BarWidth => Math.Round(Bar * 320);
}

/// <summary>
/// Friends (SPEC §8): your share file to send, friends' years to add (their share file or Spotify data download), and
/// how you compare: taste match with each, and the group's leaderboard, anthem, best match and shared favorites.
/// Everything stays in the profile; nothing is sent anywhere by Rewound.
/// </summary>
public sealed partial class FriendsViewModel : PageViewModel
{
    readonly Profile _profile;
    List<int> _years = [];
    ShareFile? _me;
    GroupComparison? _group;
    List<PairComparison> _pairs = [];
    int _loads;
    string? _pendingSpotify;

    public FriendsViewModel(Profile profile, Dialogs dialogs)
    {
        _profile = profile;
        Dialogs = dialogs;
        Share = new SharePanel((text, tone, file) => { SavedFile = file ?? ""; Banner(text, tone); });
    }

    public override string Title => "Friends";
    public Dialogs Dialogs { get; }
    public SharePanel Share { get; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PreviousYearCommand), nameof(NextYearCommand))]
    public partial int Year { get; set; } = DateTime.Now.Year;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(AddShareFileCommand), nameof(AddSpotifyCommand),
        nameof(AddSpotifyFolderCommand), nameof(ConfirmSpotifyCommand), nameof(OpenShareCommand), nameof(PreviousYearCommand), nameof(NextYearCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty] public partial string BusyText { get; set; } = "";
    [ObservableProperty] public partial string MeText { get; set; } = "";
    [ObservableProperty] public partial string MeNote { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ExportCommand))] public partial bool HasMe { get; set; }
    [ObservableProperty] public partial string FriendsTitle { get; set; } = "Friends";
    [ObservableProperty] public partial string EmptyText { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenShareCommand))] public partial bool HasComparison { get; set; }
    [ObservableProperty] public partial bool HasGroup { get; set; }
    [ObservableProperty] public partial string GroupTitle { get; set; } = "";
    [ObservableProperty] public partial string Anthem { get; set; } = "";
    [ObservableProperty] public partial string AnthemSong { get; set; } = "";
    [ObservableProperty] public partial string BestMatch { get; set; } = "";
    [ObservableProperty] public partial string MostUnique { get; set; } = "";
    [ObservableProperty] public partial string SharedFavorites { get; set; } = "";
    [ObservableProperty] public partial string Everyone { get; set; } = "";

    [ObservableProperty] public partial bool AskingName { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ConfirmSpotifyCommand))] public partial string SpotifyName { get; set; } = "";
    [ObservableProperty] public partial string SpotifyFrom { get; set; } = "";

    [ObservableProperty] public partial string BannerText { get; set; } = "";
    [ObservableProperty] public partial string BannerTone { get; set; } = "good";
    [ObservableProperty] public partial string SavedFile { get; set; } = "";
    public bool HasBanner => BannerText.Length > 0;
    public bool HasSavedFile => SavedFile.Length > 0;
    public bool HasYears => _years.Count > 1;
    public bool HasFriends => Friends.Count > 0;
    public bool HasMeNote => MeNote.Length > 0;
    partial void OnBannerTextChanged(string value) => OnPropertyChanged(nameof(HasBanner));
    partial void OnSavedFileChanged(string value) => OnPropertyChanged(nameof(HasSavedFile));
    partial void OnMeNoteChanged(string value) => OnPropertyChanged(nameof(HasMeNote));

    public ObservableCollection<FriendItem> Friends { get; } = [];
    public ObservableCollection<PairItem> Pairs { get; } = [];
    public ObservableCollection<LeaderRow> Leaderboard { get; } = [];
    public ObservableCollection<string> Matches { get; } = [];

    public override void Shown() => _ = Load();

    // ------------------------------------------------------------------ loading

    async Task Load()
    {
        int load = ++_loads;
        int year = Year;
        try
        {
            var (years, me, friends) = await Task.Run(() =>
            {
                using var store = _profile.Open();
                var snapshots = store.Snapshots();
                var friendYears = store.Friends().Select(f => f.Year);
                var ys = snapshots.Select(s => s.TakenAt.LocalDateTime.Year).Concat(friendYears).Distinct().Order().ToList();
                if (ys.Count > 0 && !ys.Contains(year)) year = ys.Where(y => snapshots.Any(s => s.TakenAt.LocalDateTime.Year == y)).DefaultIfEmpty(ys[^1]).Max();
                ShareFile? mine = null;
                if (snapshots.Any(s => s.TakenAt.LocalDateTime.Year == year))
                {
                    try
                    {
                        var report = new WrappedBuilder(store).Build(new WrappedOptions { Year = year, CountSource = ProfileSettings.CountSource(store) });
                        mine = ShareFile.FromReport(report, ProfileSettings.Name(store) ?? "You", AppInfo.Version);
                    }
                    catch (InvalidOperationException e) { AppLog.Info($"No Rewind for {year} to compare: {e.Message}"); }
                }
                return (ys, mine, FriendList.Load(store, year));
            });
            if (load != _loads) return;

            _years = years;
            OnPropertyChanged(nameof(HasYears));
            Year = year;
            _me = me;
            Show(friends);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("The Friends page couldn't load.", e);
            if (load == _loads) Banner($"Couldn't load your friends: {e.Message}", "bad");
        }
    }

    void Show(List<Friend> friends)
    {
        HasMe = _me != null;
        MeText = _me is { } me
            ? $"{me.Name}'s {me.Year}: {me.Totals.Minutes:N0} minutes, {me.Totals.Plays:N0} plays, {me.TopSongs.Count} top songs and {me.TopArtists.Count} top artists."
            : $"There's no Rewind for {Year} yet, so there's nothing of yours to share or compare. Take a snapshot first.";
        MeNote = _me?.Note ?? "";

        Friends.Clear();
        foreach (var f in friends) Friends.Add(new FriendItem(f, Remove));
        OnPropertyChanged(nameof(HasFriends));
        FriendsTitle = $"Friends in {Year}";
        EmptyText = $"No friends for {Year} yet. Ask a friend who uses Rewound for their share file, or a friend on Spotify for their data download (Spotify: Settings, Privacy, Download your data).";

        Pairs.Clear();
        Leaderboard.Clear();
        Matches.Clear();
        _pairs = [];
        _group = null;
        HasGroup = false;
        HasComparison = _me != null && friends.Count > 0;
        if (!HasComparison) return;

        var people = Comparison.Distinct([_me!, .. friends.Select(f => f.File)]);
        _pairs = [.. people.Skip(1).Select(f => Comparison.Pair(people[0], f))];
        foreach (var p in _pairs) Pairs.Add(new PairItem(p));

        if (people.Count < 3) return;
        var g = _group = Comparison.Group(people);
        HasGroup = true;
        GroupTitle = $"All {people.Count} of you";
        double max = Math.Max(1, g.ByMinutes.Max(r => r.Value));
        foreach (var (r, i) in g.ByMinutes.Select((r, i) => (r, i)))
            Leaderboard.Add(new LeaderRow(i + 1, r.Name, $"{r.Value:N0} minutes", Math.Max(0.02, r.Value / max)));
        Anthem = g.ArtistAnthem is { } a ? $"{a.Title}, in the top artists of {a.People.Count} of {people.Count}: {string.Join(", ", a.People)}" : "No artist in common yet.";
        AnthemSong = g.SongAnthem is { } s ? $"{s.Title} by {s.Artist}, for {string.Join(", ", s.People)}" : "No song in common yet.";
        BestMatch = g.BestMatch is { } b ? $"{b.A} and {b.B}, {b.Percent}% taste match" : "";
        MostUnique = g.MostUnique is { } u ? $"{u.Name}, {u.AverageMatch}% match on average" : "";
        SharedFavorites = g.SharedFavorites.Count == 0 ? "None yet: no artist is in the top 50 of half of you."
            : string.Join(", ", g.SharedFavorites.Take(12).Select(x => x.Title));
        Everyone = string.Join("   ·   ", g.Tops.Select(t => $"{t.Name}: {t.Song?.Title ?? "none"} / {t.Artist?.Name ?? "none"}"));
        foreach (var m in g.Matches.OrderByDescending(m => m.Percent)) Matches.Add($"{m.A} and {m.B}: {m.Percent}%");
    }

    // ------------------------------------------------------------------ years

    [RelayCommand(CanExecute = nameof(CanPrevious))]
    void PreviousYear() { Year = _years.Where(y => y < Year).Max(); BannerText = ""; _ = Load(); }
    bool CanPrevious() => !IsBusy && _years.Any(y => y < Year);

    [RelayCommand(CanExecute = nameof(CanNext))]
    void NextYear() { Year = _years.Where(y => y > Year).Min(); BannerText = ""; _ = Load(); }
    bool CanNext() => !IsBusy && _years.Any(y => y > Year);

    // ------------------------------------------------------------------ your share file

    [RelayCommand(CanExecute = nameof(CanExport))]
    async Task Export()
    {
        if (_me is not { } me) return;
        if (me.Name == "You")
        {
            await Dialogs.Tell("Add your name first", "Your share file shows your name to your friends. Add it in Settings (Profile, Your name), then come back.");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Save your share file",
            FileName = me.FileName(),
            DefaultExt = ShareFile.Extension,
            Filter = "Rewound share files (*.rewound)|*.rewound",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await Task.Run(() => me.Write(dialog.FileName));
            SavedFile = dialog.FileName;
            Banner($"Saved your share file to {dialog.FileName}. Send it to a friend: it has your top 50 songs, artists and albums, your top genres, totals and minutes by month, and nothing else.", "good");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Saving a share file failed.", e);
            Banner($"Couldn't save the share file: {e.Message}", "bad");
        }
    }
    bool CanExport() => HasMe && !IsBusy;

    // ------------------------------------------------------------------ adding friends

    [RelayCommand(CanExecute = nameof(NotBusy))]
    async Task AddShareFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add a friend's share file",
            Filter = "Rewound share files (*.rewound)|*.rewound",
            Multiselect = true,
        };
        if (dialog.ShowDialog() != true) return;
        foreach (var file in dialog.FileNames) await Add(file, null);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    void AddSpotify()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add a friend's Spotify data (the zip from Spotify)",
            Filter = "Spotify data download (*.zip)|*.zip",
        };
        if (dialog.ShowDialog() == true) AskName(dialog.FileName);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    void AddSpotifyFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Add a friend's Spotify data (the folder the zip unzips to)" };
        if (dialog.ShowDialog() == true) AskName(dialog.FolderName);
    }

    void AskName(string path)
    {
        _pendingSpotify = path;
        SpotifyFrom = $"From {Path.GetFileName(path.TrimEnd('\\', '/'))}. Rewound counts their {Year} plays of 30 seconds or more.";
        SpotifyName = "";
        AskingName = true;
    }

    [RelayCommand(CanExecute = nameof(CanConfirmSpotify))]
    async Task ConfirmSpotify()
    {
        if (_pendingSpotify is not { } path) return;
        AskingName = false;
        _pendingSpotify = null;
        await Add(path, SpotifyName.Trim());
    }
    bool CanConfirmSpotify() => !IsBusy && ShareFile.CleanName(SpotifyName).Length > 0;

    [RelayCommand]
    void CancelSpotify()
    {
        AskingName = false;
        _pendingSpotify = null;
    }

    async Task Add(string path, string? name)
    {
        IsBusy = true;
        BusyText = name is null ? "Reading the share file…" : "Reading the Spotify history… (a big download can take a minute)";
        BannerText = "";
        try
        {
            int year = Year;
            var file = await Task.Run(() => FriendList.Read(path, name, name is null ? null : year, AppInfo.Version));
            bool exists = await Task.Run(() => { using var store = _profile.Open(); return FriendList.Has(store, file.Name, file.Year); });
            if (exists && !await Dialogs.Ask($"Replace {file.Name}'s {file.Year}?",
                    $"You already have {file.Name}'s {file.Year}. This replaces it with the one you just chose.", "Replace"))
                return;
            await Task.Run(() => { using var store = _profile.Open(); FriendList.Add(store, file); });
            if (file.Year != Year) Year = file.Year;
            Banner($"Added {file.Name}'s {file.Year}{(file.Source == ShareSources.Spotify ? " from Spotify" : "")}: " +
                   $"{file.Totals.Minutes:N0} minutes, top artist {file.TopArtists.FirstOrDefault()?.Name ?? "none"}.", "good");
            SavedFile = "";
            await Load();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                      or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Adding a friend failed.", e);
            SavedFile = "";
            Banner(e.Message, "bad");
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    }

    async Task Remove(FriendItem item)
    {
        if (!await Dialogs.Ask($"Remove {item.Name}'s {item.Friend.File.Year}?",
                "Rewound forgets this year of theirs. Their file or Spotify download isn't touched, so you can add it again.", "Remove", danger: true))
            return;
        try
        {
            await Task.Run(() => { using var store = _profile.Open(); store.RemoveFriend(item.Friend.Id); });
            await Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Error("Removing a friend failed.", e);
            Banner($"Couldn't remove {item.Name}: {e.Message}", "bad");
        }
    }

    bool NotBusy() => !IsBusy;

    // ------------------------------------------------------------------ share images

    [RelayCommand(CanExecute = nameof(CanShare))]
    void OpenShare()
    {
        var cards = new List<ShareCardSpec>();
        if (_group is { } g) cards.Add(new ShareCardSpec("group", "group", "All of you", new { year = Year, group = g }));
        foreach (var (p, i) in _pairs.Select((p, i) => (p, i)))
            cards.Add(new ShareCardSpec($"pair-{i}", "pair", $"{p.A} and {p.B}", new { year = Year, pair = p }));
        if (cards.Count > 0) Share.Open("Share how you compare", cards, _pairs, $"Friends {Year}");
    }
    bool CanShare() => HasComparison && !IsBusy;

    [RelayCommand] void ShowSaved() => Shell.Reveal(SavedFile);
    [RelayCommand] void DismissBanner() => BannerText = "";

    void Banner(string text, string tone)
    {
        BannerTone = tone;
        BannerText = text;
    }
}
