using System.Text.Json;
using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class PublishedReleaseTests
{
    private static readonly Uri ReleasesPage = new("https://github.com/Markio520/FileKite/releases");

    [Fact]
    public void StableReleaseRemindsOnlyUntilThatVersionIsSkipped()
    {
        using var document = JsonDocument.Parse("""
            {"tag_name":"v1.2","body":"- 悬浮搜索", "html_url":"https://github.com/Markio520/FileKite/releases/tag/v1.2"}
            """);
        var release = Assert.IsType<PublishedRelease>(PublishedRelease.Parse(document.RootElement, ReleasesPage));
        Assert.Equal(new Version(1, 2, 0), release.Version);
        Assert.Equal("- 悬浮搜索", release.Notes);
        Assert.Equal("/Markio520/FileKite/releases/tag/v1.2", release.Page.AbsolutePath);
        Assert.True(release.ShouldRemind("1.1.0", "1.1.1"));
        Assert.False(release.ShouldRemind("1.1.0", "v1.2.0.0"));
        Assert.False(release.ShouldRemind("1.2.0", ""));
    }

    [Theory]
    [InlineData("{\"tag_name\":\"v1.2.0-preview\",\"prerelease\":true}")]
    [InlineData("{\"tag_name\":\"v1.2.0\",\"draft\":true}")]
    [InlineData("{\"tag_name\":123}")]
    public void InvalidOrUnpublishedReleaseDoesNotNotify(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Null(PublishedRelease.Parse(document.RootElement, ReleasesPage));
    }

    [Fact]
    public void LinkMustStayOnProjectReleasesAndExistingOptOutIsPreserved()
    {
        using var document = JsonDocument.Parse("""
            {"tag_name":"v1.2.0", "html_url":"https://github.com/other/project/releases/tag/v1.2.0"}
            """);
        Assert.Equal(ReleasesPage, PublishedRelease.Parse(document.RootElement, ReleasesPage)!.Page);
        Assert.True(new AppSettings().CheckUpdatesAtStartup);
        var existing = AppPreferences.Parse("""{"CheckUpdatesAtStartup":false,"SkippedUpdateVersion":"1.2.0"}""");
        Assert.False(existing.CheckUpdatesAtStartup);
        Assert.True(existing.AllowInAppUpdates);
        Assert.True(existing.AutoDownloadUpdates);
        Assert.False(AppPreferences.Parse("""{"AllowInAppUpdates":false}""").AllowInAppUpdates);
        Assert.False(AppPreferences.Parse("""{"AutoDownloadUpdates":false}""").AutoDownloadUpdates);
        Assert.Equal("1.2.0", existing.SkippedUpdateVersion);
    }

    private static object Asset(string name, string? url = null) => new
    {
        name, size = 8192,
        browser_download_url = url ?? $"https://github.com/Markio520/FileKite/releases/download/v1.3.0/{name}",
        digest = $"sha256:{new string('f', 64)}"
    };

    [Theory]
    [InlineData(Architecture.X64, "x64")]
    [InlineData(Architecture.Arm64, "arm64")]
    [InlineData(Architecture.X86, "x86")]
    public void SelectsPackageForProcessArchitectureAndChecksum(Architecture arch, string suffix)
    {
        var packages = new[] { "x64", "arm64", "x86" }.Select(a => Asset($"FileKite-v1.3.0-win-{a}.zip"));
        var name = $"FileKite-v1.3.0-win-{suffix}.zip";
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v1.3.0", assets = packages.Append(Asset(name + ".sha256")).Append(Asset("SHA256SUMS.txt")) });
        var release = PublishedRelease.Parse(json, ReleasesPage, arch)!;
        Assert.Equal(name, release.Package!.Name);
        Assert.Equal(8192, release.Package.Size);
        Assert.Equal(new string('f', 64), release.Package.Sha256);
        Assert.Equal(name + ".sha256", release.Checksum!.Name);
        Assert.Null(PublishedRelease.Parse(json, ReleasesPage, Architecture.Arm)!.Package);
    }

    [Fact]
    public void DeltaRequiresExactTargetArchitectureBaseAndUnambiguousTrustedAsset()
    {
        const string stem = "FileKite-v1.3.0-win-x64";
        var delta = stem + ".from-v1.2.0.zip";
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v1.3.0", assets = new[] {
            Asset(stem + ".zip"), Asset(stem + ".manifest.json"), Asset(delta),
            Asset(stem + ".from-v1.1.0.zip"), Asset(stem + ".from-v1.1.0.zip"),
            Asset(stem + ".from-v1.2.zip"), Asset(stem + ".from-v1.0.0.zip", "https://example.org/file"),
            Asset(stem.Replace("x64", "x86") + ".from-v1.0.0.zip") } });
        var parsed = PublishedRelease.Parse(json, ReleasesPage, Architecture.X64)!;
        Assert.Equal(stem + ".manifest.json", parsed.Manifest!.Name);
        Assert.Equal(delta, Assert.Single(parsed.Deltas).Value.Name);
        Assert.Contains(new Version(1, 2, 0), parsed.Deltas.Keys);
        Assert.Equal(stem + ".zip", parsed.Package!.Name);
    }

    [Fact]
    public void AcceptsReleaseAssetWithoutLeadingVPrefix()
    {
        const string name = "FileKite-1.3.0-win-x64.zip";
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v1.3.0", assets = new[] { Asset(name) } });
        var release = PublishedRelease.Parse(json, ReleasesPage, Architecture.X64)!;
        Assert.Equal(name, release.Package!.Name);
    }

    [Theory]
    [InlineData("https://github.com.evil.test/Markio520/FileKite/releases/download/v1.3.0/FileKite-v1.3.0-win-x64.zip")]
    [InlineData("http://github.com/Markio520/FileKite/releases/download/v1.3.0/FileKite-v1.3.0-win-x64.zip")]
    [InlineData("https://github.com/other/FileKite/releases/download/v1.3.0/FileKite-v1.3.0-win-x64.zip")]
    [InlineData("https://user@github.com/Markio520/FileKite/releases/download/v1.3.0/FileKite-v1.3.0-win-x64.zip")]
    public void UntrustedAssetFallsBackToReleasePage(string url)
    {
        string name = "FileKite-v1.3.0-win-x64.zip";
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v1.3.0", assets = new[] { Asset(name, url) } });
        var release = PublishedRelease.Parse(json, ReleasesPage, Architecture.X64)!;
        Assert.Null(release.Package);
        Assert.Equal(ReleasesPage, release.Page);
    }

    [Fact]
    public void UntrustedChecksumDoesNotDowngradeToUncheckedInstall()
    {
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v1.3.0", assets = new[] {
            Asset("FileKite-v1.3.0-win-x64.zip"), Asset("SHA256SUMS.txt", "https://example.org/sums") } });
        Assert.Null(PublishedRelease.Parse(json, ReleasesPage, Architecture.X64)!.Package);
    }
}
