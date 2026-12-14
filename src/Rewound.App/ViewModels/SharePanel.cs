using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;

namespace Rewound.App.ViewModels;

/// <summary>A card to share: <paramref name="Card"/> is its kind in share.js, <paramref name="Data"/> what it shows.</summary>
public sealed record ShareCardSpec(string Key, string Card, string Title, object Data);

/// <summary>One share image in the panel: its picture, and Copy.</summary>
public sealed partial class ShareCardItem(ShareCardSpec spec, ShareFormat format, byte[] png, Action<ShareCardItem> copy) : ObservableObject
{
    public ShareCardSpec Spec { get; } = spec;
    public ShareFormat Format { get; } = format;
    public byte[] Png { get; } = png;
    public string Title => Spec.Title;
    public BitmapSource Image { get; } = Load(png);
    public double ThumbWidth => Format == ShareFormat.Story ? 198 : 264;
    public double ThumbHeight => Format == ShareFormat.Story ? 352 : 264;

    [RelayCommand] void Copy() => copy(this);

    static BitmapSource Load(byte[] png)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 540;
        bmp.StreamSource = new MemoryStream(png);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

/// <summary>
/// Share images (SPEC §7, §8), in place of a page's content: its cards as story (1080 x 1920) or square (1080 x 1080)
/// PNGs. Copy puts one on the clipboard; Save all writes every card in both sizes to a folder in Pictures\Rewound.
/// Images are drawn when the panel opens and kept until what they show changes.
/// </summary>
public sealed partial class SharePanel : ObservableObject
{
    readonly Action<string, string, string?> _banner;
    readonly Dictionary<(string Key, ShareFormat Format), byte[]?> _made = [];
    IReadOnlyList<ShareCardSpec> _specs = [];
    object? _for;
    string _folder = "Rewound";
    ShareRenderer? _renderer;
    ShareFormat _format = ShareFormat.Story;
    int _draws;

    /// <param name="banner">Shows a message on the page: text, tone, and a file to show in its folder.</param>
    public SharePanel(Action<string, string, string?> banner)
    {
        _banner = banner;
        Formats =
        [
            new(ShareFormat.Story, "Story (1080 × 1920)", SetFormat),
            new(ShareFormat.Square, "Square (1080 × 1080)", SetFormat),
        ];
        Formats.Sync(_format);
    }

    public IReadOnlyList<Choice<ShareFormat>> Formats { get; }
    public ObservableCollection<ShareCardItem> Cards { get; } = [];

    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string Heading { get; set; } = "Share";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    public partial bool IsDrawing { get; set; }

    [ObservableProperty] public partial string Note { get; set; } = "";
    public bool HasNote => Note.Length > 0;
    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(HasNote));

    /// <summary>Where Save all puts them: Pictures\Rewound\{folder}.</summary>
    public static string Folder(string folder) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Rewound", folder);

    /// <param name="key">What the cards show; images already drawn are kept while it's the same object.</param>
    /// <param name="folder">The folder in Pictures\Rewound for Save all, such as "Rewind 2026".</param>
    public void Open(string heading, IReadOnlyList<ShareCardSpec> cards, object key, string folder)
    {
        if (!ReferenceEquals(key, _for))
        {
            _for = key;
            _made.Clear();
        }
        Heading = heading;
        _specs = cards;
        _folder = folder;
        IsOpen = true;
        _ = Draw();
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        _draws++;   // a drawing under way stops showing
        _renderer?.Dispose();
        _renderer = null;
        IsDrawing = false;
    }

    void SetFormat(ShareFormat format)
    {
        _format = format;
        Formats.Sync(format);
        if (IsOpen) _ = Draw();
    }

    /// <summary>Shows the cards in the chosen size, drawing the ones not made yet.</summary>
    async Task Draw()
    {
        int draw = ++_draws;
        var format = _format;
        var specs = _specs;
        Cards.Clear();
        IsDrawing = true;
        Note = "Making your images…";
        try
        {
            foreach (var spec in specs)
            {
                var png = await Make(spec, format);
                if (draw != _draws) return;
                if (png != null) Cards.Add(new ShareCardItem(spec, format, png, Copy));
            }
            Note = Cards.Count == 0 ? "There's nothing to share yet." : "";
        }
        catch (Exception e) when (e is TimeoutException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException
                                      or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            AppLog.Error("Making share images failed.", e);
            if (draw == _draws) Note = $"Rewound couldn't make the images: {e.Message}";
        }
        finally
        {
            if (draw == _draws) IsDrawing = false;
        }
    }

    async Task<byte[]?> Make(ShareCardSpec spec, ShareFormat format)
    {
        if (_made.TryGetValue((spec.Key, format), out var png)) return png;
        _renderer ??= new ShareRenderer();
        png = await _renderer.Render(spec.Card, format, spec.Data);
        _made[(spec.Key, format)] = png;
        return png;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    async Task SaveAll()
    {
        IsDrawing = true;
        Note = "Saving your images…";
        try
        {
            string folder = Folder(_folder);
            Directory.CreateDirectory(folder);
            string? first = null;
            int saved = 0;
            foreach (var format in Enum.GetValues<ShareFormat>())
            {
                int n = 0;
                foreach (var spec in _specs)
                {
                    if (await Make(spec, format) is not { } png) continue;
                    string file = Path.Combine(folder, $"{++n} {Safe(spec.Title)} ({(format == ShareFormat.Story ? "story" : "square")}).png");
                    await File.WriteAllBytesAsync(file, png);
                    first ??= file;
                    saved++;
                }
            }
            Note = "";
            _banner($"Saved {saved} share images (story and square) to {folder}.", "good", first);
        }
        catch (Exception e) when (e is TimeoutException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Saving share images failed.", e);
            Note = $"Rewound couldn't save the images: {e.Message}";
        }
        finally { IsDrawing = false; }
    }
    bool CanSave() => !IsDrawing;

    static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => bad.Contains(c) ? ' ' : c)]).Trim();
    }

    void Copy(ShareCardItem card)
    {
        // The clipboard can be busy for a moment (another app reading it); try a few times.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var data = new DataObject();
                data.SetData("PNG", new MemoryStream(card.Png));
                data.SetImage(Full(card.Png));
                Clipboard.SetDataObject(data, true);
                _banner($"Copied \"{card.Title}\" ({(card.Format == ShareFormat.Story ? "story" : "square")}). Paste it into a message or a post.", "good", null);
                return;
            }
            catch (COMException) when (attempt < 4)
            {
                Thread.Sleep(60);
            }
            catch (COMException e)
            {
                AppLog.Error("Copying a share image failed.", e);
                _banner("Couldn't copy the image: another app is using the clipboard. Try again.", "bad", null);
                return;
            }
        }
    }

    /// <summary>The image at full size (the thumbnail is decoded smaller).</summary>
    static BitmapSource Full(byte[] png)
    {
        var frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }
}
