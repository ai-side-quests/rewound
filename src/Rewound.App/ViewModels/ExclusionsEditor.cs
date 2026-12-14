using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Storage;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>An excluded playlist, artist or song (with Remove), or a match that can be excluded (with Exclude).</summary>
public sealed partial class ExclusionRow(ExclusionItem item, Action<ExclusionItem> act)
{
    public ExclusionItem Item { get; } = item;
    public string KindText => Item.Kind switch { ExclusionKinds.Playlist => "Playlist", ExclusionKinds.Artist => "Artist", _ => "Song" };
    public string Display => Item.Display;
    public string Detail => Item.Detail;

    [RelayCommand] void Act() => act(Item);
}

/// <summary>
/// Settings → Exclusions (SPEC §6, §11): playlists, artists or songs left out of every stat, the Rewind, Rewound
/// playlists and anything shared. Pick a kind, type a few letters, and exclude a match. Saved as it's changed.
/// </summary>
public sealed partial class ExclusionsEditor : ObservableObject
{
    readonly Profile _profile;
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(250) };
    ExclusionCatalog? _catalog;
    string _kind = ExclusionKinds.Playlist;

    public ExclusionsEditor(Profile profile)
    {
        _profile = profile;
        Kinds =
        [
            new(ExclusionKinds.Playlist, "Playlist", SetKind),
            new(ExclusionKinds.Artist, "Artist", SetKind),
            new(ExclusionKinds.Track, "Song", SetKind),
        ];
        Kinds.Sync(_kind);
        _typing.Tick += (_, _) => { _typing.Stop(); Search(); };
    }

    public IReadOnlyList<Choice<string>> Kinds { get; }
    public ObservableCollection<ExclusionRow> Items { get; } = [];
    public ObservableCollection<ExclusionRow> Matches { get; } = [];

    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial string MatchNote { get; set; } = "";

    public bool HasItems => Items.Count > 0;
    public string SummaryText => Items.Count == 0
        ? "Nothing is left out."
        : $"{Items.Count} left out, covering {Items.Sum(i => i.Item.Songs):N0} songs (a song can be in more than one).";
    public string Placeholder => _kind switch
    {
        ExclusionKinds.Playlist => "Type part of a playlist name, like Christmas",
        ExclusionKinds.Artist => "Type part of an artist's name",
        _ => "Type part of a song title or artist",
    };
    public bool HasMatchNote => MatchNote.Length > 0;
    partial void OnMatchNoteChanged(string value) => OnPropertyChanged(nameof(HasMatchNote));

    partial void OnSearchTextChanged(string value)
    {
        _typing.Stop();
        _typing.Start();
    }

    void SetKind(string kind)
    {
        _kind = kind;
        Kinds.Sync(kind);
        OnPropertyChanged(nameof(Placeholder));
        Search();
    }

    /// <summary>Reads the exclusions and what could be excluded (in the background).</summary>
    public async Task Load()
    {
        try
        {
            _catalog = _profile.Exists ? await Task.Run(() => { using var store = _profile.Open(); return ExclusionCatalog.Load(store); }) : null;
        }
        catch (Exception e)
        {
            AppLog.Error("Couldn't read the exclusions.", e);
            _catalog = null;
        }
        Items.Clear();
        foreach (var i in _catalog?.Current ?? []) Items.Add(new ExclusionRow(i, Remove));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(SummaryText));
        Search();
    }

    void Search()
    {
        Matches.Clear();
        MatchNote = "";
        if (_catalog is null || SearchText.Trim().Length == 0) return;
        var found = _catalog.Search(_kind, SearchText);
        foreach (var m in found) Matches.Add(new ExclusionRow(m, Add));
        if (found.Count == 0)
            MatchNote = _kind == ExclusionKinds.Playlist
                ? "No playlist by that name. Rewound knows the playlists your snapshots have seen."
                : "Nothing matches that.";
    }

    async void Add(ExclusionItem item) => await Edit(store => store.AddExclusion(item.Kind, item.Value), clearSearch: true);
    async void Remove(ExclusionItem item) => await Edit(store => store.RemoveExclusion(item.Kind, item.Value), clearSearch: false);

    async Task Edit(Action<RewoundStore> edit, bool clearSearch)
    {
        try
        {
            await Task.Run(() => { using var store = _profile.Open(); edit(store); });
        }
        catch (Exception e)
        {
            AppLog.Error("Couldn't change the exclusions.", e);
            MatchNote = $"Couldn't save that: {e.Message}";
            return;
        }
        if (clearSearch) SearchText = "";
        await Load();
    }
}
