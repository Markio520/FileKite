using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Updates;

namespace FileAssistant.Infrastructure.Tests;

public sealed class PortableDeltaTests : IDisposable
{
    private const string Stem = "FileKite-v2.0.0-win-x64";
    private const string Engine = "app/Engines/bin/engine.exe";
    private const string Owned = "app/Runtime/FileKite.package-paths.txt";
    private const string Obsolete = "app/Runtime/obsolete.dll";
    private const string Added = "app/Runtime/new.dll";
    private const string Uninstall = "卸载 FileKite.exe";
    private readonly string temp = Directory.CreateTempSubdirectory("FileKite-delta-").FullName;
    private string Root => Path.Combine(temp, "portable");
    private string AppDir => Path.Combine(Root, "app");
    private string Profile => Path.Combine(temp, "profile");
    private readonly Dictionary<string, string> baseline;
    private readonly Dictionary<string, string> target;
    private readonly Dictionary<string, byte[]> assets = [];
    private readonly List<string> requests = [];

    public PortableDeltaTests()
    {
        baseline = UpdatePackage.RequiredPaths.Concat([Uninstall, Engine, Obsolete, "app/Licenses/license.txt"])
            .ToDictionary(p => p, p => "old " + p);
        baseline[Owned] = string.Join("\n", baseline.Keys.Append(Owned));
        target = new(baseline) { [Uninstall] = "new uninstaller", [Added] = "new library", ["FileKite.exe"] = "updated" };
        target.Remove(Obsolete);
        target[Owned] = string.Join("\n", target.Keys);
        foreach (var entry in baseline) WriteLocal(entry.Key, entry.Value);
        WriteLocal("app/Engines/personal.ini", "user");
        Directory.CreateDirectory(Profile);
        File.WriteAllText(Path.Combine(Profile, "settings.json"), "preferences");
        MakeAssets();
    }

    private void WriteLocal(string path, string text)
    {
        var file = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private void MakeAssets(string[]? deleted = null)
    {
        static object[] Inventory(Dictionary<string, string> files) => files.Select(pair =>
        {
            var data = Encoding.UTF8.GetBytes(pair.Value);
            return (object)new { path = pair.Key, size = data.Length, sha256 = Hash(data),
                group = pair.Key.StartsWith("app/Engines/") ? "Engines" : "Application" };
        }).ToArray();
        var metadata = JsonSerializer.Serialize(new { schema = 1, version = "2.0.0", architecture = "x64",
            files = Inventory(target), baseVersion = "1.0.0", baseFiles = Inventory(baseline), deleted = deleted ?? [Obsolete] });
        assets[Stem + ".manifest.json"] = Encoding.UTF8.GetBytes(metadata);
        assets[Stem + ".zip"] = Zip(target);
        var payload = target.Where(p => p.Key == Uninstall || baseline.GetValueOrDefault(p.Key) != p.Value).ToDictionary();
        payload[PortableManifest.DeltaEntry] = metadata;
        assets[Stem + ".from-v1.0.0.zip"] = Zip(payload);
    }

    private static byte[] Zip(Dictionary<string, string> files)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var pair in files)
            {
                using var stream = zip.CreateEntry(pair.Key).Open();
                stream.Write(Encoding.UTF8.GetBytes(pair.Value));
            }
        return output.ToArray();
    }

    private async Task<DownloadedRelease> Download(string installed = "1.0.0")
    {
        var page = new Uri("https://github.com/Markio520/FileKite/releases");
        var json = JsonSerializer.SerializeToElement(new { tag_name = "v2.0.0", assets = assets.Select(p => new {
            name = p.Key, size = p.Value.Length, digest = "sha256:" + Hash(p.Value),
            browser_download_url = $"{page}/download/v2.0.0/{p.Key}" }) });
        using var client = new HttpClient(new Handler(name => { requests.Add(name); return assets[name]; }));
        return await ReleaseDownload.StageAsync(client, PublishedRelease.Parse(json, page, Architecture.X64)!,
            Profile, null, default, Version.Parse(installed), AppDir);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeltaUpdatesOrRollsBackTheEntireInventoryIncludingUninstallerAndDeletions(bool fail)
    {
        var package = await Download();
        Assert.Equal(new[] { Stem + ".manifest.json", Stem + ".from-v1.0.0.zip" }, requests);
        Assert.True(await package.CanApplyAsync(AppDir, default));
        if (fail)
        {
            Assert.Throws<IOException>(() => PortableUpdate.Install(AppDir, package.Path, package.Sha256, Profile, () =>
            {
                Assert.False(File.Exists(Path.Combine(Root, Obsolete)));
                Assert.Equal(target[Uninstall], File.ReadAllText(Path.Combine(Root, Uninstall)));
                throw new IOException("Simulated activation failure");
            }));
        }
        else PortableUpdate.Install(AppDir, package.Path, package.Sha256, Profile);
        foreach (var file in fail ? baseline : target)
            Assert.Equal(file.Value, File.ReadAllText(Path.Combine(Root, file.Key)));
        Assert.False(File.Exists(Path.Combine(Root, fail ? Added : Obsolete)));
        Assert.Equal("user", File.ReadAllText(Path.Combine(AppDir, "Engines/personal.ini")));
        Assert.Equal("preferences", File.ReadAllText(Path.Combine(Profile, "settings.json")));
    }

    [Theory]
    [InlineData("missing engine")]
    [InlineData("corrupt engine")]
    [InlineData("changed runtime")]
    [InlineData("no base asset")]
    [InlineData("invalid deletion")]
    [InlineData("corrupt delta")]
    public async Task FallsBackToTheFullPackageAndRepairsBundledFiles(string reason)
    {
        if (reason == "missing engine") File.Delete(Path.Combine(Root, Engine));
        if (reason == "corrupt engine") WriteLocal(Engine, new string('x', baseline[Engine].Length));
        if (reason == "changed runtime") WriteLocal("app/Runtime/FileAssistant.App.dll", "changed");
        if (reason == "invalid deletion") MakeAssets(["app/Engines/personal.ini"]);
        if (reason == "corrupt delta") assets[Stem + ".from-v1.0.0.zip"] = [0, 1, 2];
        var package = await Download(reason == "no base asset" ? "1.2.0" : "1.0.0");
        Assert.Equal(Stem + ".zip", requests.Last());
        if (reason != "corrupt delta") Assert.DoesNotContain(Stem + ".from-v1.0.0.zip", requests);
        PortableUpdate.Install(AppDir, package.Path, package.Sha256, Profile);
        Assert.Equal(target[Engine], File.ReadAllText(Path.Combine(Root, Engine)));
        Assert.Equal("user", File.ReadAllText(Path.Combine(AppDir, "Engines/personal.ini")));
    }

    [Fact]
    public async Task APreviousManifestCannotClaimAMixedInFileForDeletion()
    {
        const string personal = "app/Engines/personal.ini";
        const string mixed = "app/Runtime/personal.txt";
        WriteLocal(mixed, "user");
        baseline.Add(mixed, "user");
        MakeAssets([Obsolete, mixed]);
        var package = await Download();
        Assert.Equal(Stem + ".zip", requests.Last());
        Assert.DoesNotContain(Stem + ".from-v1.0.0.zip", requests);
        PortableUpdate.Install(AppDir, package.Path, package.Sha256, Profile);
        Assert.Equal("user", File.ReadAllText(Path.Combine(Root, mixed)));
        Assert.Equal("user", File.ReadAllText(Path.Combine(Root, personal)));
    }

    [Fact]
    public async Task RefusesToOverwriteANewlyOccupiedPathEvenAfterDownload()
    {
        var package = await Download();
        WriteLocal(Added, "personal file");
        Assert.False(await package.CanApplyAsync(AppDir, default));
        Assert.Throws<InvalidDataException>(() => PortableUpdate.Install(AppDir, package.Path, package.Sha256, Profile));
        var full = await Download();
        Assert.Throws<InvalidDataException>(() => PortableUpdate.Install(AppDir, full.Path, full.Sha256, Profile));
        Assert.Equal("personal file", File.ReadAllText(Path.Combine(Root, Added)));
        Assert.Equal(baseline[Uninstall], File.ReadAllText(Path.Combine(Root, Uninstall)));
    }

    private sealed class Handler(Func<string, byte[]> fetch) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fetch(request.RequestUri!.Segments.Last())) });
    }

    public void Dispose() => Directory.Delete(temp, true);
}
