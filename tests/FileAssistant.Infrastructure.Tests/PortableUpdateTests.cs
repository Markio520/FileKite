using System.IO.Compression;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileAssistant.Infrastructure.Updates;

namespace FileAssistant.Infrastructure.Tests;

public sealed class PortableUpdateTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("FileKite-update-test-").FullName;
    private string AppDir => Path.Combine(root, "portable", "app");
    private string Runtime => Path.Combine(AppDir, "Runtime");
    private string Profile => Path.Combine(root, "profile");
    private string Archive => Path.Combine(root, "test.zip");
    private const string Prefix = "FileKite/app/Runtime/";

    public PortableUpdateTests()
    {
        Directory.CreateDirectory(Runtime);
        File.WriteAllText(Path.Combine(root, "portable", "FileKite.exe"), "old launcher");
        File.WriteAllText(Path.Combine(Runtime, "FileAssistant.App.exe"), "old app");
        File.WriteAllText(Path.Combine(Runtime, "FileAssistant.App.deps.json"), "old deps");
    }

    private void Package(Action<ZipArchive>? extra = null)
    {
        using var file = File.Create(Archive);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        Add(zip, "FileKite/FileKite.exe", "new launcher");
        foreach (string extension in new[] { "exe", "dll", "deps.json", "runtimeconfig.json", "pri" })
            Add(zip, Prefix + "FileAssistant.App." + extension, "new app " + extension);
        extra?.Invoke(zip);
    }

    private static void Add(ZipArchive zip, string name, string data)
    {
        using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        output.Write(Encoding.UTF8.GetBytes(data));
    }

    [Theory]
    [InlineData("../../outside.txt")]
    [InlineData("../Engines/replace.dll")]
    [InlineData("Files/../a.txt")]
    [InlineData("/outside")]
    [InlineData(@"C:\outside")]
    [InlineData("file.txt:stream")]
    [InlineData("NUL.txt")]
    [InlineData("folder./file")]
    [InlineData("folder /file")]
    [InlineData("APPLIC~1/test")]
    [InlineData("FILEASSISTANT.APP.EXE")]
    public void Unsafe_and_aliased_names_are_rejected_before_any_replacement(string path)
    {
        Package(zip => Add(zip, Prefix + path, "invalid"));
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Validate(Archive, default));
        Assert.Equal("old app", File.ReadAllText(Path.Combine(Runtime, "FileAssistant.App.exe")));
    }

    [Fact]
    public void Rejects_links_file_directory_collisions_and_incomplete_packages()
    {
        Package(zip => zip.CreateEntry(Prefix + "link").ExternalAttributes = unchecked((int)0xa0000000));
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Validate(Archive, default));
        Package(zip => Add(zip, Prefix + "FileAssistant.App.exe/file", "bad"));
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Validate(Archive, default));
        using (var file = File.Create(Archive))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create)) Add(zip, "FileKite/FileKite.exe", "incomplete");
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Validate(Archive, default));
    }

    [Fact]
    public void Bad_crc_and_substitution_after_validation_are_rejected()
    {
        Package(zip => Add(zip, Prefix + "extra", "CRC fixture payload"));
        string original = UpdatePackage.Validate(Archive, default);
        var bytes = File.ReadAllBytes(Archive);
        int offset = bytes.AsSpan().IndexOf("CRC fixture payload"u8);
        Assert.True(offset > 0);
        bytes[offset] ^= 0xff;
        File.WriteAllBytes(Archive, bytes);
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Validate(Archive, default));
        Package(zip => Add(zip, Prefix + "other", "different valid package"));
        Assert.Throws<InvalidDataException>(() => PortableUpdate.Install(AppDir, Archive, original, Profile));
        Assert.Equal("old launcher", File.ReadAllText(Path.Combine(root, "portable", "FileKite.exe")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replaces_grouped_or_flat_installations_and_preserves_external_engines_and_user_files(bool grouped)
    {
        string app = grouped ? AppDir : Runtime;
        string engines = Directory.CreateDirectory(Path.Combine(app, "Engines")).FullName;
        File.WriteAllText(Path.Combine(engines, "user.exe"), "installed engine");
        File.WriteAllText(Path.Combine(app, "user.txt"), "personal");
        Directory.CreateDirectory(Profile);
        File.WriteAllText(Path.Combine(Profile, "settings.json"), "saved profile");
        Package(zip =>
        {
            Add(zip, "FileKite/README.md", "notes");
            Add(zip, "FileKite/CHANGELOG.md", "changes");
            Add(zip, "FileKite/app/Licenses/license.txt", "license");
            Add(zip, "FileKite/app/Engines/user.exe", "package engine");
        });
        PortableUpdate.Install(app, Archive, UpdatePackage.Validate(Archive, default), Profile);
        Assert.Equal("new app exe", File.ReadAllText(Path.Combine(Runtime, "FileAssistant.App.exe")));
        Assert.Equal("license", File.ReadAllText(Path.Combine(app, "Licenses", "license.txt")));
        Assert.Equal("personal", File.ReadAllText(Path.Combine(app, "user.txt")));
        Assert.Equal("installed engine", File.ReadAllText(Path.Combine(engines, "user.exe")));
        Assert.Equal("saved profile", File.ReadAllText(Path.Combine(Profile, "settings.json")));
        Assert.Equal(grouped ? "new launcher" : "old launcher", File.ReadAllText(Path.Combine(root, "portable", "FileKite.exe")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void File_lock_or_failed_restart_rolls_back_all_replaced_and_new_files(bool blockFile)
    {
        string dll = Path.Combine(Runtime, "FileAssistant.App.dll");
        File.WriteAllText(dll, "old dll");
        using var locked = blockFile ? new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        Package(zip => Add(zip, Prefix + "languages/en.txt", "new"));
        string hash = UpdatePackage.Validate(Archive, default);
        Assert.ThrowsAny<IOException>(() => PortableUpdate.Install(AppDir, Archive, hash, Profile,
            () => throw new IOException("restart fixture")));
        Assert.Equal("old launcher", File.ReadAllText(Path.Combine(root, "portable", "FileKite.exe")));
        Assert.Equal("old app", File.ReadAllText(Path.Combine(Runtime, "FileAssistant.App.exe")));
        Assert.Equal("old dll", File.ReadAllText(dll));
        Assert.Equal("old deps", File.ReadAllText(Path.Combine(Runtime, "FileAssistant.App.deps.json")));
        Assert.False(File.Exists(Path.Combine(Runtime, "FileAssistant.App.pri")));
        Assert.False(Directory.Exists(Path.Combine(Runtime, "languages")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "portable"), ".filekite-update-*"));
    }

    [Fact]
    public void Profile_inside_installation_is_protected()
    {
        string profile = Directory.CreateDirectory(Path.Combine(Runtime, "data")).FullName;
        File.WriteAllText(Path.Combine(profile, "settings.json"), "old");
        Package(zip => Add(zip, Prefix + "data/settings.json", "replace"));
        string hash = UpdatePackage.Validate(Archive, default);
        Assert.Throws<InvalidDataException>(() => PortableUpdate.Install(AppDir, Archive, hash, profile));
        Assert.Equal("old", File.ReadAllText(Path.Combine(profile, "settings.json")));
    }

    [Fact]
    public void Existing_junction_to_user_data_blocks_installation_and_hard_linked_original_is_preserved()
    {
        Directory.CreateDirectory(Profile);
        string data = Path.Combine(Profile, "personal.txt");
        File.WriteAllText(data, "original");
        string linked = Path.Combine(Runtime, "redirect");
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "/d", "/c", "mklink", "/J", linked, Profile }) start.ArgumentList.Add(arg);
        using var link = Process.Start(start)!;
        link.WaitForExit();
        Assert.Equal(0, link.ExitCode);
        try
        {
            Package(zip => Add(zip, Prefix + "redirect/personal.txt", "bad"));
            string hash = UpdatePackage.Validate(Archive, default);
            Assert.Throws<InvalidDataException>(() => PortableUpdate.Install(AppDir, Archive, hash, Profile));
        }
        finally { Directory.Delete(linked); }
        Assert.Equal("original", File.ReadAllText(data));
        Assert.True(CreateHardLinkW(Path.Combine(Runtime, "paired.txt"), data, 0));
        Package(zip => Add(zip, Prefix + "paired.txt", "updated"));
        PortableUpdate.Install(AppDir + Path.DirectorySeparatorChar, Archive, UpdatePackage.Validate(Archive, default), Profile);
        Assert.Equal("updated", File.ReadAllText(Path.Combine(Runtime, "paired.txt")));
        Assert.Equal("original", File.ReadAllText(data));
    }

    [Fact]
    public async Task Reuses_verified_cached_package_and_prunes_stale_update_folders()
    {
        Package();
        var bytes = File.ReadAllBytes(Archive);
        var hash = UpdatePackage.Validate(Archive, default);
        const string name = "FileKite-v1.3.0-win-x64.zip";
        var url = $"https://github.com/Markio520/FileKite/releases/download/v1.3.0/{name}";
        var json = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            tag_name = "v1.3.0",
            assets = new[] { new { name, size = bytes.LongLength, browser_download_url = url, digest = "sha256:" + hash.ToLowerInvariant() } }
        });
        var release = Core.Settings.PublishedRelease.Parse(json, new Uri("https://github.com/Markio520/FileKite/releases"), Architecture.X64)!;
        var stale = Directory.CreateDirectory(Path.Combine(Profile, "Updates", "v1.2.1")).FullName;
        File.WriteAllText(Path.Combine(stale, "old.zip"), "stale");

        int fetches = 0;
        using var client = new HttpClient(new StubHandler(_ =>
        {
            fetches++;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }));

        var first = await ReleaseDownload.StageAsync(client, release, Profile, null, default);
        Assert.Equal(1, fetches);
        Assert.Equal(hash, first.Sha256);
        Assert.False(Directory.Exists(stale));

        // Second call reuses the verified file on disk without downloading again.
        var second = await ReleaseDownload.StageAsync(client, release, Profile, null, default);
        Assert.Equal(1, fetches);
        Assert.Equal(first.Path, second.Path);

        // Corrupting the cached zip forces a fresh download and re-verification.
        var corrupted = (byte[])bytes.Clone();
        corrupted[^1] ^= 0xff;
        File.WriteAllBytes(first.Path, corrupted);
        var third = await ReleaseDownload.StageAsync(client, release, Profile, null, default);
        Assert.Equal(2, fetches);
        Assert.Equal(hash, third.Sha256);

        ReleaseDownload.PruneOldPackages(Profile, removeAtOrBelow: new Version(1, 3, 0));
        Assert.False(Directory.Exists(Path.GetDirectoryName(third.Path)!));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string path, string existing, nint security);

    public void Dispose() => Directory.Delete(root, true);
}
