using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.Updates;

public sealed record DownloadedRelease(string Path, string Sha256);
public sealed record ReleaseTransferProgress(long Bytes, long Total, bool Verifying = false);

public static class ReleaseDownload
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });

    public static Task<DownloadedRelease> StageAsync(PublishedRelease release, string profileDirectory,
        IProgress<ReleaseTransferProgress>? progress, CancellationToken token) =>
        StageAsync(Client, release, profileDirectory, progress, token);

    internal static async Task<DownloadedRelease> StageAsync(HttpClient client, PublishedRelease release, string profileDirectory,
        IProgress<ReleaseTransferProgress>? progress, CancellationToken token)
    {
        var package = release.Package ?? throw new InvalidOperationException("No compatible release asset.");
        var directory = Path.Combine(profileDirectory, "Updates", $"v{release.Version}");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, package.Name);
        var part = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            string? expected = null;
            if (release.Checksum is { } checksum)
            {
                if (checksum.Size > 1024 * 1024) throw new InvalidDataException("Release checksum list exceeds 1 MiB.");
                using var contents = new MemoryStream();
                await CopyAssetAsync(client, checksum, contents, null, token).ConfigureAwait(false);
                var bytes = contents.ToArray();
                CheckHash(checksum.Sha256, Convert.ToHexString(SHA256.HashData(bytes)));
                expected = ReadChecksum(Encoding.UTF8.GetString(bytes), package.Name,
                    checksum.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));
            }
            if (await TryVerifyCachedAsync(target, package, expected, progress, token).ConfigureAwait(false) is { } cached)
                return cached;
            await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true))
                await CopyAssetAsync(client, package, output, progress, token).ConfigureAwait(false);
            progress?.Report(new(package.Size, package.Size, Verifying: true));
            var hash = await Task.Run(() => UpdatePackage.Validate(part, token), token).ConfigureAwait(false);
            CheckHash(package.Sha256, hash);
            CheckHash(expected, hash);
            token.ThrowIfCancellationRequested();
            File.Move(part, target, overwrite: true);
            PruneOldPackages(profileDirectory, keepVersion: release.Version);
            return new(target, hash);
        }
        finally { File.Delete(part); }
    }

    private static async Task<DownloadedRelease?> TryVerifyCachedAsync(string target, ReleaseAsset package,
        string? expectedChecksum, IProgress<ReleaseTransferProgress>? progress, CancellationToken token)
    {
        try
        {
            var info = new FileInfo(target);
            if (!info.Exists || info.Length != package.Size) return null;
            progress?.Report(new(package.Size, package.Size, Verifying: true));
            var hash = await Task.Run(() => UpdatePackage.Validate(target, token), token).ConfigureAwait(false);
            CheckHash(package.Sha256, hash);
            CheckHash(expectedChecksum, hash);
            return new(target, hash);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    public static void PruneOldPackages(string profileDirectory, Version? keepVersion = null, Version? removeAtOrBelow = null)
    {
        try
        {
            var updatesDir = Path.Combine(profileDirectory, "Updates");
            if (!Directory.Exists(updatesDir)) return;
            foreach (var dir in Directory.EnumerateDirectories(updatesDir))
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(name) || !name.StartsWith('v') && !name.StartsWith('V')) continue;
                if (!Version.TryParse(name[1..], out var version)) continue;
                var normalized = version.Revision > 0 ? version : new Version(version.Major, version.Minor, Math.Max(0, version.Build));
                if (keepVersion is not null && normalized == keepVersion) continue;
                if (removeAtOrBelow is not null && normalized > removeAtOrBelow) continue;
                try { Directory.Delete(dir, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string ReadChecksum(string contents, string packageName, bool allowBareHash)
    {
        var lines = contents.TrimStart('\uFEFF').Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? expected = null;
        foreach (var line in lines)
        {
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 && !(allowBareHash && lines.Length == 1 && parts.Length == 1)) continue;
            if (parts.Length == 2 && !parts[1].TrimStart('*').Equals(packageName, StringComparison.OrdinalIgnoreCase)) continue;
            if (parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit) || expected is not null)
                throw new InvalidDataException("Invalid or ambiguous release checksum.");
            expected = parts[0];
        }
        return expected ?? throw new InvalidDataException("No checksum for the selected release package.");
    }

    private static void CheckHash(string? expected, string actual)
    {
        if (expected is not null && !expected.Equals(actual, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release SHA-256 mismatch.");
    }

    private static async Task CopyAssetAsync(HttpClient client, ReleaseAsset asset, Stream destination,
        IProgress<ReleaseTransferProgress>? progress, CancellationToken token)
    {
        var url = asset.DownloadUrl;
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            if (!asset.AllowsDownload(url)) throw new InvalidDataException("Untrusted release download URL.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("FileKite-Updater/1");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out url))
                    throw new InvalidDataException("Invalid release download redirect.");
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
                throw new InvalidDataException("Release download size does not match GitHub metadata.");
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            var timer = Stopwatch.StartNew();
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > asset.Size) throw new InvalidDataException("Release download exceeds its declared size.");
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                if (timer.ElapsedMilliseconds >= 100 || total == asset.Size)
                {
                    progress?.Report(new(total, asset.Size));
                    timer.Restart();
                }
            }
            if (total != asset.Size) throw new InvalidDataException("Incomplete release download.");
            return;
        }
        throw new InvalidDataException("Too many release download redirects.");
    }
}
