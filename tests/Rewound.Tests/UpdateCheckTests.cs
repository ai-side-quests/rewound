using System.Net;
using System.Security.Cryptography;
using Rewound.Core.Updates;
using Xunit;

namespace Rewound.Tests;

/// <summary>The updater's engine: reading GitHub's latest release, comparing versions and checking the download.</summary>
public class UpdateCheckTests
{
    static string Release(string tag = "v0.9.0", bool prerelease = false, bool draft = false, string? digest = null,
                          string asset = "Rewound-Setup-0.9.0.exe", string host = "github.com", long size = 1234) => $$"""
        {
          "html_url": "https://github.com/ai-side-quests/rewound/releases/tag/{{tag}}",
          "tag_name": "{{tag}}",
          "name": "Rewound 0.9.0",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "published_at": "2026-12-16T20:00:00Z",
          "assets": [
            { "name": "notes.md", "state": "uploaded", "size": 10, "browser_download_url": "https://github.com/x/y/releases/download/{{tag}}/notes.md" },
            { "name": "{{asset}}", "state": "uploaded", "size": {{size}},
              "digest": {{(digest is null ? "null" : $"\"{digest}\"")}},
              "browser_download_url": "https://{{host}}/ai-side-quests/rewound/releases/download/{{tag}}/{{asset}}" }
          ]
        }
        """;

    [Fact]
    public void Reads_the_installer_of_a_release()
    {
        string sha = new string('a', 64);
        var r = UpdateCheck.Parse(Release(digest: "sha256:" + sha.ToUpperInvariant()))!;
        Assert.Equal(new Version(0, 9, 0), r.Version);
        Assert.Equal("v0.9.0", r.Tag);
        Assert.Equal("Rewound 0.9.0", r.Title);
        Assert.Equal("Rewound-Setup-0.9.0.exe", r.InstallerName);
        Assert.Equal("https://github.com/ai-side-quests/rewound/releases/download/v0.9.0/Rewound-Setup-0.9.0.exe", r.InstallerUrl);
        Assert.Equal(1234, r.Size);
        Assert.Equal(sha, r.Sha256);
        Assert.Equal("https://github.com/ai-side-quests/rewound/releases/tag/v0.9.0", r.PageUrl);
        Assert.Null(UpdateCheck.Parse(Release(digest: "md5:abc"))!.Sha256);
    }

    [Fact]
    public void Skips_what_it_shouldnt_install()
    {
        Assert.Null(UpdateCheck.Parse(Release(prerelease: true)));
        Assert.Null(UpdateCheck.Parse(Release(draft: true)));
        Assert.Null(UpdateCheck.Parse(Release(tag: "latest")));
        Assert.Null(UpdateCheck.Parse(Release(asset: "Something-Else.exe")));
        Assert.Null(UpdateCheck.Parse(Release(asset: "Rewound-Setup-0.9.0.zip")));
        Assert.Null(UpdateCheck.Parse(Release(host: "example.com")));
        Assert.Null(UpdateCheck.Parse("[]"));
    }

    [Theory]
    [InlineData("v0.9.0", "0.8.0", true)]
    [InlineData("v0.9.0", "0.8.9", true)]
    [InlineData("v0.9.0", "0.9.0", false)]
    [InlineData("v0.9.0", "0.10.0", false)]
    [InlineData("v1.0", "0.9.0", true)]
    [InlineData("v1.0", "1.0.0", false)]
    public void Compares_versions(string tag, string current, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(UpdateCheck.Parse(Release(tag: tag)), current));

    [Fact]
    public void Only_asks_and_downloads_from_GitHub_over_HTTPS()
    {
        Assert.True(UpdateCheck.IsApiUrl(UpdateCheck.DefaultUrl));
        Assert.True(UpdateCheck.IsApiUrl("https://api.github.com/repositories/123/releases/latest"));
        Assert.False(UpdateCheck.IsApiUrl("http://api.github.com/repos/a/b/releases/latest"));
        Assert.False(UpdateCheck.IsApiUrl("https://api.github.com.example.com/x"));
        Assert.False(UpdateCheck.IsDownloadUrl("https://objects.example.com/Rewound-Setup-0.9.0.exe"));
    }

    [Fact]
    public async Task A_repository_without_releases_is_no_update()
    {
        using var http = new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var result = await UpdateCheck.Check(http, UpdateCheck.DefaultUrl);
        Assert.Null(result.Release);
    }

    [Fact]
    public async Task Keeps_the_final_url_after_a_redirect()
    {
        const string moved = "https://api.github.com/repositories/42/releases/latest";
        // The real handler follows the redirect and leaves the last request on the response; the fake does the same.
        using var http = new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Release()),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, moved),
        }));
        var result = await UpdateCheck.Check(http, UpdateCheck.DefaultUrl);
        Assert.Equal(moved, result.FinalUrl);
        Assert.Equal(new Version(0, 9, 0), result.Release!.Version);
    }

    [Fact]
    public async Task Downloads_and_checks_the_installer()
    {
        byte[] file = RandomNumberGenerator.GetBytes(200_000);
        string sha = Convert.ToHexStringLower(SHA256.HashData(file));
        using var http = new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) }));
        string folder = Path.Combine(Path.GetTempPath(), "rewound-update-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var good = UpdateCheck.Parse(Release(size: file.Length, digest: "sha256:" + sha))!;
            double last = 0;
            string path = await UpdateCheck.Download(http, good, folder, new Progress<double>(p => last = p));
            Assert.Equal(file, await File.ReadAllBytesAsync(path));
            Assert.Equal("Rewound-Setup-0.9.0.exe", Path.GetFileName(path));

            var tampered = good with { Sha256 = new string('0', 64) };
            await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.Download(http, tampered, folder));
            var shorter = good with { Size = file.Length + 1 };
            await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.Download(http, shorter, folder));
            var bigger = good with { Size = file.Length - 1 };
            await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.Download(http, bigger, folder));
            Assert.Empty(Directory.GetFiles(folder, "*.part"));
        }
        finally { Directory.Delete(folder, true); }
    }

    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var response = answer(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }
}
