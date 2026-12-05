using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Updates;

namespace FileAssistant.Infrastructure.Tests;

public sealed class ReleaseDownloadTests : IDisposable
{
    private const string Name = "FileKite-v1.3.0-win-x64.zip";
    private const string Cdn = "https://release-assets.githubusercontent.com/package";
    private readonly string profile = Path.Combine(Path.GetTempPath(), "FileKite-update-download-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task StreamsAndVerifiesPortablePackageAcrossTrustedRedirect()
    {
        var zip = Package();
        var hash = Convert.ToHexString(SHA256.HashData(zip));
        var checksum = Encoding.UTF8.GetBytes($"{new string('a', 64)} *other.zip\n{hash} *{Name}\n");
        var release = Release(zip, checksum);
        var seen = new List<Uri>();
        using var client = Transport((url, _) =>
        {
            seen.Add(url);
            if (url == release.Checksum!.DownloadUrl) return Bytes(checksum);
            return url == release.Package!.DownloadUrl ? Redirect(Cdn) : Bytes(zip);
        });
        var progress = new ProgressList();
        var staged = await ReleaseDownload.StageAsync(client, release, profile, progress, CancellationToken.None);
        Assert.Equal(new Uri(Cdn), seen.Last());
        Assert.Equal(Path.Combine(profile, "Updates", "v1.3.0", Name), staged.Path);
        Assert.Equal(hash, staged.Sha256, ignoreCase: true);
        Assert.Equal(zip, await File.ReadAllBytesAsync(staged.Path));
        Assert.Contains(progress.Values, p => p.Bytes == zip.Length && p.Total == zip.Length && !p.Verifying);
        Assert.True(progress.Values.Last().Verifying);
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(staged.Path)!));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com.evil.test/payload")]
    [InlineData("https://github.com/other/project/releases/download/v9/pkg.zip")]
    [InlineData("http://release-assets.githubusercontent.com/payload")]
    [InlineData("https://release-assets.githubusercontent.com:444/payload")]
    public async Task RejectsRedirectBeforeContactingDestination(string location)
    {
        int requests = 0;
        using var client = Transport((_, _) => { requests++; return Redirect(location); });
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseDownload.StageAsync(client, Release(Package()),
            profile, new ProgressList(), CancellationToken.None));
        Assert.Equal(1, requests);
        Assert.Empty(Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ChecksumMismatchDoesNotPublishPackage()
    {
        var zip = Package();
        var checksum = Encoding.UTF8.GetBytes($"{new string('0', 64)} *{Name}");
        var release = Release(zip, checksum);
        using var client = Transport((url, _) => Bytes(url == release.Checksum!.DownloadUrl ? checksum : zip));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseDownload.StageAsync(client, release, profile,
            new ProgressList(), CancellationToken.None));
        Assert.Empty(Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancellationAndTruncationRemovePartialFiles()
    {
        using var cts = new CancellationTokenSource();
        var zip = Package();
        var release = Release(zip);
        using var interrupted = Transport((_, token) =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Bytes(zip);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReleaseDownload.StageAsync(interrupted, release, profile, new ProgressList(), cts.Token));
        using var truncated = Transport((_, _) => Bytes(zip[..^1]));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ReleaseDownload.StageAsync(truncated, release, profile, new ProgressList(), CancellationToken.None));
        Assert.Empty(Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void BareHashIsOnlyValidForAnUnambiguousPackageSidecar()
    {
        var hash = new string('b', 64);
        Assert.Equal(hash, ReleaseDownload.ReadChecksum(hash, Name, allowBareHash: true));
        Assert.Throws<InvalidDataException>(() => ReleaseDownload.ReadChecksum(hash, Name, allowBareHash: false));
        Assert.Throws<InvalidDataException>(() => ReleaseDownload.ReadChecksum($"{hash} *x86.zip", Name, true));
        Assert.Throws<InvalidDataException>(() => ReleaseDownload.ReadChecksum($"{hash} *{Name}\n{hash} *{Name}", Name, false));
    }

    private static byte[] Package()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in new[] { "FileKite.exe", "app/Runtime/FileAssistant.App.exe", "app/Runtime/FileAssistant.App.dll",
                "app/Runtime/FileAssistant.App.pri", "app/Runtime/FileAssistant.App.deps.json", "app/Runtime/FileAssistant.App.runtimeconfig.json" })
            {
                using var entry = archive.CreateEntry("FileKite/" + file).Open();
                entry.Write("sample"u8);
            }
        }
        return stream.ToArray();
    }

    private static PublishedRelease Release(byte[] zip, byte[]? checksum = null)
    {
        var page = new Uri("https://github.com/Markio520/FileKite/releases");
        object Asset(string name, byte[] content) => new { name, size = content.Length,
            browser_download_url = $"{page}/download/v1.3.0/{name}", digest = $"sha256:{Convert.ToHexString(SHA256.HashData(content))}" };
        var assets = new List<object> { Asset(Name, zip) };
        if (checksum is not null) assets.Add(Asset("SHA256SUMS.txt", checksum));
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v1.3.0", assets });
        return PublishedRelease.Parse(json, page, Architecture.X64)!;
    }

    private sealed class ProgressList : IProgress<ReleaseTransferProgress>
    {
        public List<ReleaseTransferProgress> Values { get; } = [];
        public void Report(ReleaseTransferProgress value) => Values.Add(value);
    }

    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found) { Headers = { Location = new(location) } };
    private static HttpClient Transport(Func<Uri, CancellationToken, HttpResponseMessage> response) => new(new Handler(response));
    private sealed class Handler(Func<Uri, CancellationToken, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(response(request.RequestUri!, token));
    }

    public void Dispose()
    {
        if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
    }
}
