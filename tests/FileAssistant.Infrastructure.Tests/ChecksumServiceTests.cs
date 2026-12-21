using FileAssistant.Core.Features.Checksums;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Infrastructure.Tests;

public sealed class ChecksumServiceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("fk-hash-").FullName;
    private readonly ChecksumService service = new();
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(ChecksumAlgorithm.Sha256, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData(ChecksumAlgorithm.Md5, "d41d8cd98f00b204e9800998ecf8427e")]
    [InlineData(ChecksumAlgorithm.Sha1, "da39a3ee5e6b4b0d3255bfef95601890afd80709")]
    public async Task Empty(ChecksumAlgorithm algorithm, string digest)
    {
        var path = Path.Combine(root, "empty");
        File.WriteAllBytes(path, []);
        Assert.Equal(digest, await service.ComputeAsync(path, algorithm, null, default));
        Assert.True(Checksum.Matches(digest, " \t" + digest.ToUpperInvariant().Insert(8, "  \n")));
        Assert.False(Checksum.Matches(digest, digest + "0"));
    }

    private sealed class Callback(Action<ChecksumProgress> action) : IProgress<ChecksumProgress>
    {
        public void Report(ChecksumProgress value) => action(value);
    }

    [Fact]
    public async Task MultipleChunksAndCancellation()
    {
        var path = Path.Combine(root, "large");
        var bytes = new byte[8_000_007];
        new Random(10).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        var progress = new List<ChecksumProgress>();
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
            await service.ComputeAsync(path, default, new Callback(progress.Add), default));
        Assert.True(progress[0].Bytes < bytes.Length);
        Assert.Equal(bytes.Length, progress[^1].Bytes);
        using var source = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ComputeAsync(path, default, new Callback(_ => source.Cancel()), source.Token));
    }

    [Fact]
    public async Task RoundTripAndMissingFile()
    {
        var sub = Directory.CreateDirectory(Path.Combine(root, "a b")).FullName;
        var files = new List<ChecksumEntry>();
        foreach (var path in new[] { Path.Combine(root, "测试.txt"), Path.Combine(sub, "测试.txt") })
        {
            File.WriteAllText(path, path);
            files.Add(new(path, await service.ComputeAsync(path, default, null, default)));
        }
        var pathList = await service.ExportAsync(root, files, default);
        File.Delete(files[0].Path);
        Assert.Equal(files, await service.ReadManifestAsync(pathList, default));
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.ComputeAsync(files[0].Path, default, null, default));
    }

    [Fact]
    public async Task BatchReportsMissingAndModifiedWithoutStopping()
    {
        var files = new List<ChecksumEntry>();
        foreach (var name in new[] { "gone", "changed", "intact" })
        {
            var path = Path.Combine(root, name);
            File.WriteAllText(path, name);
            files.Add(new(path, await service.ComputeAsync(path, default, null, default)));
        }
        var manifest = await service.ExportAsync(root, files, default);
        File.Delete(files[0].Path);
        File.WriteAllText(files[1].Path, "different");
        var entries = await service.ReadManifestAsync(manifest, default);
        var results = new List<ChecksumResult>();
        await foreach (var item in service.VerifyAsync(entries, default, null, default)) results.Add(item);
        Assert.NotEmpty(results[0].Error);
        Assert.False(results[1].Passed);
        Assert.True(results[2].Passed);
    }

    [Theory]
    [InlineData("CON.txt")]
    [InlineData("../escape")]
    [InlineData(@"\\server\share")]
    [InlineData("file:stream")]
    public async Task UnsafeManifestRejected(string relative)
    {
        var path = Path.Combine(root, "x.sha256");
        File.WriteAllText(path, new string('f', 64) + " *" + relative);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadManifestAsync(path, default));
    }
}
