using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;
using Rewound.Core.Wrapped;

namespace Rewound.App.ViewModels;

/// <summary>One share image in the panel: its picture, and Copy.</summary>
public sealed partial class ShareCardItem(ShareCardKind kind, ShareFormat format, byte[] png, Action<ShareCardItem> copy) : ObservableObject
{
    public ShareCardKind Kind { get; } = kind;
    public ShareFormat Format { get; } = format;
    public byte[] Png { get; } = png;
    public string Title => Kind.Title;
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
/// Share images (SPEC §7), over the Rewind pages: the cards of the Rewind on screen as story (1080 x 1920) or square
/// (1080 x 1080) PNGs. Copy puts one on the clipboard; Save all writes every card in both sizes to a folder in
/// Pictures. Images are drawn when the panel opens and kept until the Rewind changes.
/// </summary>
public sealed partial class SharePanel : ObservableObject
{
    readonly Action<string, string, string?> _banner;
    readonly Dictionary<(string Card, ShareFormat Format), byte[]?> _made = [];
    WrappedReport? _report;
    ShareRenderer? _renderer;
    ShareFormat _format = ShareFormat.Story;
    int _draws;

    /// <param name="banner">Shows a message on the Rewind page: text, tone, and a file to show in its folder.</param>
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

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    public partial bool IsDrawing { get; set; }

    [ObservableProperty] public partial string Note { get; set; } = "";
    public bool HasNote => Note.Length > 0;
    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(HasNote));

    /// <summary>Where Save all puts them: Pictures\Rewound\Rewind {year}.</summary>
    public static string Folder(int year) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Rewound", $"Rewind {year}");

    public void Open(WrappedReport report)
    {
        if (!ReferenceEquals(report, _report))
        {
            _report = report;
            _made.Clear();
        }
        IsOpen = true;
        _ = Draw();
    }

    [RelayCommand]
    void Close()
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
        if (_report is not { } report) return;
        int draw = ++_draws;
        var format = _format;
        Cards.Clear();
        IsDrawing = true;
        Note = "Making your images…";
        try
        {
            foreach (var kind in ShareRenderer.Cards)
            {
                var png = await Make(report, kind, format);
                if (draw != _draws) return;
                if (png != null) Cards.Add(new ShareCardItem(kind, format, png, Copy));
            }
            Note = Cards.Count == 0 ? "This Rewind has nothing to share yet." : "";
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

    async Task<byte[]?> Make(WrappedReport report, ShareCardKind kind, ShareFormat format)
    {
        if (_made.TryGetValue((kind.Id, format), out var png)) return png;
        _renderer ??= new ShareRenderer();
        png = await _renderer.Render(report, kind.Id, format);
        _made[(kind.Id, format)] = png;
        return png;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    async Task SaveAll()
    {
        if (_report is not { } report) return;
        IsDrawing = true;
        Note = "Saving your images…";
        try
        {
            string folder = Folder(report.Year);
            Directory.CreateDirectory(folder);
            string? first = null;
            int saved = 0;
            foreach (var format in Enum.GetValues<ShareFormat>())
            {
                int n = 0;
                foreach (var kind in ShareRenderer.Cards)
                {
                    if (await Make(report, kind, format) is not { } png) continue;
                    string file = Path.Combine(folder, $"{++n} {kind.Title} ({(format == ShareFormat.Story ? "story" : "square")}).png");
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
