using System.Text.Json;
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
        Assert.Equal("1.2.0", existing.SkippedUpdateVersion);
    }
}
