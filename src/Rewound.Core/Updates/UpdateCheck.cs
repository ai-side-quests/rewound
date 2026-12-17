using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rewound.Core.Updates;

/// <summary>A published release with an installer Rewound can run.</summary>
/// <param name="Sha256">The installer's SHA-256 (lowercase hex) when GitHub gives one.</param>
public sealed record ReleaseInfo(
    Version Version, string Tag, string Title, string PageUrl,
    string InstallerUrl, string InstallerName, long Size, string? Sha256, DateTimeOffset? Published);

/// <summary>What a check found: the latest release (null when there's none with an installer) and where it was read.</summary>
public sealed record CheckResult(ReleaseInfo? Release, string FinalUrl);

/// <summary>A check or download that didn't work, with a message for the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The updater's engine (SPEC §3 Updates): asks GitHub for the latest release, and downloads its installer. Only
/// reads from api.github.com and downloads from github.com, over HTTPS, and checks the file's size and SHA-256.
/// It never installs anything: the app runs the installer, and only after the user asks.
/// </summary>
public static partial class UpdateCheck
{
    public const string DefaultUrl = "https://api.github.com/repos/ai-side-quests/rewound/releases/latest";

    [GeneratedRegex(@"^Rewound-Setup-[0-9][0-9A-Za-z.\-]*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex InstallerAsset();

    /// <summary>"v0.9.0" or "0.9.0" as a version with three parts; null if it isn't one.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        int plus = text.IndexOfAny(['+', '-']);
        if (plus >= 0) text = text[..plus];
        return Version.TryParse(text, out var v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : null;
    }

    /// <summary>Whether <paramref name="release"/> is newer than the running <paramref name="current"/> version.</summary>
    public static bool IsNewer(ReleaseInfo? release, string current) =>
        release != null && ParseVersion(current) is { } mine && release.Version > mine;

    /// <summary>A URL the check may ask: HTTPS on api.github.com.</summary>
    public static bool IsApiUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>A URL an installer may come from: HTTPS on github.com (which redirects to its own download servers).</summary>
    public static bool IsDownloadUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads GitHub's release JSON. Null for a draft or pre-release, a tag that isn't a version, or a release without
    /// an installer (Rewound-Setup-x.y.z.exe) from github.com.
    /// </summary>
    public static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
        string tag = Text(root, "tag_name") ?? "";
        if (ParseVersion(tag) is not { } version) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        foreach (var asset in assets.EnumerateArray())
        {
            string? name = Text(asset, "name"), url = Text(asset, "browser_download_url");
            if (name is null || !InstallerAsset().IsMatch(name) || !IsDownloadUrl(url)) continue;
            if (Text(asset, "state") is { } state && state != "uploaded") continue;
            long size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            string? sha = Text(asset, "digest") is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                          && digest[7..] is { Length: 64 } hex && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null;
            DateTimeOffset? published = DateTimeOffset.TryParse(Text(root, "published_at"), out var p) ? p : null;
            string page = Text(root, "html_url") is { } html && Uri.TryCreate(html, UriKind.Absolute, out var h) && h.Scheme == Uri.UriSchemeHttps
                ? html : "https://github.com/ai-side-quests/rewound/releases";
            string title = Text(root, "name") is { Length: > 0 } t ? t : $"Rewound {version}";
            return new ReleaseInfo(version, tag, title, page, url!, name, size, sha, published);
        }
        return null;
    }

    static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Asks GitHub for the latest release. Redirects are followed (a renamed repository redirects), and the final URL
    /// comes back so it can be kept. A repository without releases yet is no release, not an error.
    /// </summary>
    public static async Task<CheckResult> Check(HttpClient http, string url, CancellationToken cancel = default)
    {
        if (!IsApiUrl(url)) url = DefaultUrl;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, cancel);
        string final = response.RequestMessage?.RequestUri?.AbsoluteUri is { } f && IsApiUrl(f) ? f : url;
        if (response.StatusCode == HttpStatusCode.NotFound) return new CheckResult(null, final);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new UpdateException("GitHub is limiting how often it can be asked. Try again in an hour.");
        if (!response.IsSuccessStatusCode)
            throw new UpdateException($"GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
        string json = await response.Content.ReadAsStringAsync(cancel);
        try { return new CheckResult(Parse(json), final); }
        catch (JsonException e) { throw new UpdateException("GitHub's answer couldn't be read.", e); }
    }

    /// <summary>
    /// Downloads the release's installer into <paramref name="folder"/> and checks its size and SHA-256. Returns the
    /// file's path. A file that doesn't match is deleted. <paramref name="progress"/> gets 0 to 1.
    /// </summary>
    public static async Task<string> Download(HttpClient http, ReleaseInfo release, string folder,
                                               IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (!IsDownloadUrl(release.InstallerUrl) || !InstallerAsset().IsMatch(release.InstallerName))
            throw new UpdateException("The release's installer isn't on GitHub, so Rewound won't download it.");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, release.InstallerName), part = path + ".part";
        try
        {
            using (var response = await http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                if (!response.IsSuccessStatusCode)
                    throw new UpdateException($"GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}) to the download.");
                if (response.RequestMessage?.RequestUri is { Scheme: not "https" })
                    throw new UpdateException("The download was redirected away from HTTPS, so Rewound stopped it.");
                long total = release.Size > 0 ? release.Size : response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(cancel);
                await using var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (release.Size > 0 && done > release.Size)
                        throw new UpdateException("The download is bigger than GitHub said it would be, so Rewound stopped it.");
                    if (total > 0) progress?.Report(Math.Min(1, (double)done / total));
                }
                if (release.Size > 0 && done != release.Size)
                    throw new UpdateException("The download stopped before the end. Try again.");
                string sha = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (release.Sha256 != null && sha != release.Sha256)
                    throw new UpdateException("The downloaded installer doesn't match the one on GitHub, so Rewound won't run it. Try again.");
            }
            File.Move(part, path, overwrite: true);
            progress?.Report(1);
            return path;
        }
        catch
        {
            TryDelete(part);
            throw;
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
