using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewound.App.Helpers;
using Rewound.App.Services;
using Rewound.Core.Diagnostics;

namespace Rewound.App.ViewModels;

public sealed record ReleaseItem(Release Release, bool IsNewest, bool IsCurrent)
{
    public string VersionLabel => $"v{Release.Version}";
    public string DateText => Release.Date.ToString("MM/dd/yyyy");
    public string Title => Release.Title;
    public IReadOnlyList<string> Changes => Release.Changes;
}

/// <summary>Changelog: every release, newest first. Opening it clears the rail's dot.</summary>
public sealed class ChangelogViewModel : PageViewModel
{
    public override string Title => "Changelog";

    public IReadOnlyList<ReleaseItem> Releases { get; } = Helpers.Releases.All
        .Select((r, i) => new ReleaseItem(r, i == 0, r.Version == AppInfo.Version)).ToList();
}

public sealed record DetailRow(string Label, string Value);

/// <summary>About: what Rewound is, who made it, and what this copy is running (with Copy details).</summary>
public sealed partial class AboutViewModel(Profile profile, SettingsStore settings) : PageViewModel
{
    public override string Title => "About";
    public string Name => AppInfo.Name;
    public string VersionLabel => AppInfo.VersionLabel;
    public string Tagline => AppInfo.Tagline;
    public string Description => AppInfo.Description;
    public string MadeBy => $"Made by {AppInfo.Author}";
    public string LicenseText => $"Open source under the {AppInfo.License}. Not affiliated with Apple or Spotify.";

    [ObservableProperty] public partial IReadOnlyList<DetailRow> Details { get; set; } = [];
    [ObservableProperty] public partial string BannerText { get; set; } = "";
    public bool HasBanner => BannerText.Length > 0;
    partial void OnBannerTextChanged(string value) => OnPropertyChanged(nameof(HasBanner));

    public override void Shown()
    {
        BannerText = "";
        Details =
        [
            new("Version", AppInfo.Version),
            new(".NET", Environment.Version.ToString()),
            new("Windows", Environment.OSVersion.Version.ToString()),
            new("Data folder", profile.DataFolder),
            new("Settings file", settings.FilePath),
            new("Log file", AppLog.FilePath ?? "(not started)"),
        ];
    }

    [RelayCommand]
    async Task CopyDetails()
    {
        string text = $"{AppInfo.Name} {AppInfo.Version}{Environment.NewLine}" +
                      string.Join(Environment.NewLine, Details.Select(d => $"{d.Label}: {d.Value}"));
        try
        {
            Clipboard.SetText(text);
            BannerText = "Copied. Paste it into an e-mail or an issue.";
        }
        catch (System.Runtime.InteropServices.COMException e)
        {
            AppLog.Error("Couldn't copy to the clipboard.", e);
            BannerText = "Couldn't reach the clipboard. Try again in a moment.";
        }
        await Task.Delay(TimeSpan.FromSeconds(4));
        BannerText = "";
    }

    [RelayCommand] void OpenDataFolder() => Shell.Open(profile.DataFolder);
    [RelayCommand] void OpenLogFolder() => Shell.Open(Path.GetDirectoryName(AppLog.FilePath ?? "") ?? profile.DataFolder);
    [RelayCommand] void OpenRepo() => Shell.Open(AppInfo.RepoUrl);
}
