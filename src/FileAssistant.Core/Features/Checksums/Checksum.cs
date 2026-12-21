namespace FileAssistant.Core.Features.Checksums;

public enum ChecksumAlgorithm { Sha256, Md5, Sha1 }

public sealed record ChecksumEntry(string Path, string Digest);
public sealed record ChecksumProgress(long Bytes, long Length, int Index = 0);
public sealed record ChecksumResult(ChecksumEntry Entry, string Actual, string Error)
{
    public bool Passed => Error.Length == 0 && (Entry.Digest.Length == 0 || Checksum.Matches(Actual, Entry.Digest));
}

public interface IChecksumService
{
    Task<string> ComputeAsync(string path, ChecksumAlgorithm algorithm, IProgress<ChecksumProgress>? progress, CancellationToken token);
    IAsyncEnumerable<ChecksumResult> VerifyAsync(IReadOnlyList<ChecksumEntry> entries, ChecksumAlgorithm algorithm,
        IProgress<ChecksumProgress>? progress, CancellationToken token);
    Task<IReadOnlyList<ChecksumEntry>> ReadManifestAsync(string path, CancellationToken token);
    Task<string> ExportAsync(string directory, IReadOnlyList<ChecksumEntry> entries, CancellationToken token);
}

public static class Checksum
{
    public static bool Matches(string digest, string expected) =>
        digest.Length > 0 && string.Equals(digest, string.Concat(expected.Where(c => !char.IsWhiteSpace(c))), StringComparison.OrdinalIgnoreCase);

    public static bool IsSha256(string digest) => digest.Length == 64 && digest.All(char.IsAsciiHexDigit);
}
