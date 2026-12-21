using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Checksums;

namespace FileAssistant.Infrastructure.FileSystem;

public sealed class ChecksumService : IChecksumService
{
    public async IAsyncEnumerable<ChecksumResult> VerifyAsync(IReadOnlyList<ChecksumEntry> entries, ChecksumAlgorithm algorithm,
        IProgress<ChecksumProgress>? progress, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            ChecksumResult result;
            try
            {
                var actual = await Task.Run(() => ComputeFileAsync(entry.Path, algorithm, progress, i, token), token).ConfigureAwait(false);
                result = new(entry, actual, "");
            }
            catch (Exception error) when (SpaceScanner.IsFileError(error) || error is CryptographicException)
            {
                result = new(entry, "", error.Message);
            }
            yield return result;
        }
    }

    public Task<string> ComputeAsync(string path, ChecksumAlgorithm algorithm, IProgress<ChecksumProgress>? progress, CancellationToken token) =>
        ComputeFileAsync(path, algorithm, progress, 0, token);

    private static async Task<string> ComputeFileAsync(string path, ChecksumAlgorithm algorithm, IProgress<ChecksumProgress>? progress,
        int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var hash = IncrementalHash.CreateHash(algorithm switch
        {
            ChecksumAlgorithm.Sha256 => HashAlgorithmName.SHA256,
            ChecksumAlgorithm.Sha1 => HashAlgorithmName.SHA1,
            ChecksumAlgorithm.Md5 => HashAlgorithmName.MD5,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        });
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        var length = stream.Length;
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            long next = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0) break;
                hash.AppendData(buffer, 0, read);
                if (Environment.TickCount64 >= next)
                {
                    progress?.Report(new(stream.Position, length, index));
                    next = Environment.TickCount64 + 100;
                }
            }
            token.ThrowIfCancellationRequested();
            progress?.Report(new(length, length, index));
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public async Task<IReadOnlyList<ChecksumEntry>> ReadManifestAsync(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var results = new List<ChecksumEntry>();
        await foreach (var line in File.ReadLinesAsync(path, token))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            if (line.Length <= 66 || !Checksum.IsSha256(line[..64]) || line[64] != ' ' || line[65] is not (' ' or '*'))
                throw new InvalidDataException();
            results.Add(new(Resolve(directory, line[66..]), line[..64]));
        }
        return results.Count > 0 ? results : throw new InvalidDataException();
    }

    private static string Resolve(string directory, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':')) throw new InvalidDataException();
        var current = directory;
        foreach (var part in relative.Split('/', '\\'))
        {
            if (part == ".") continue;
            try { NamingRulesEngine.ValidateName(part); }
            catch (ArgumentException error) { throw new InvalidDataException(null, error); }
            current = Path.Combine(current, part);
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return current;
    }

    public async Task<string> ExportAsync(string directory, IReadOnlyList<ChecksumEntry> entries, CancellationToken token)
    {
        if (entries.Count == 0) throw new InvalidDataException();
        var lines = new List<string>();
        foreach (var item in entries)
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(directory, item.Path).Replace('\\', '/');
            if (!Checksum.IsSha256(item.Digest) || !Resolve(directory, relative).Equals(Path.GetFullPath(item.Path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            lines.Add($"{item.Digest}  {relative}");
        }
        var path = Path.Combine(directory, $"Checksums-{DateTime.Now:yyyyMMdd-HHmmss-fff}.sha256");
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using var writer = new StreamWriter(output);
        foreach (var line in lines) await writer.WriteLineAsync(line.AsMemory(), token);
        return path;
    }
}
