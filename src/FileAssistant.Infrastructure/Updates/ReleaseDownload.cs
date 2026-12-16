using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.Updates;

public sealed record DownloadedRelease(string Path, string Sha256)
{
    internal PortableManifest? Delta { get; init; }
    public Task<bool> CanApplyAsync(string appDirectory, CancellationToken token) => Delta == null
        ? Task.FromResult(true) : Task.Run(() =>
        {
            try { return Delta.MatchesBase(Directory.GetParent(appDirectory)!.FullName, token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
        }, token);
}
public sealed record ReleaseTransferProgress(long Bytes, long Total, bool Verifying = false);

public static class ReleaseDownload
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });

    public static Task<DownloadedRelease> StageAsync(PublishedRelease release, string profileDirectory,
        IProgress<ReleaseTransferProgress>? progress, CancellationToken token, Version? installed = null) =>
        StageAsync(Client, release, profileDirectory, progress, token, installed, Core.BundledLayout.AppDirectory);

    internal static async Task<DownloadedRelease> StageAsync(HttpClient client, PublishedRelease release, string profileDirectory,
        IProgress<ReleaseTransferProgress>? progress, CancellationToken token, Version? installed = null, string? appDirectory = null)
    {
        var package = release.Package ?? throw new InvalidOperationException("No compatible release asset.");
        var directory = Path.Combine(profileDirectory, "Updates", $"v{release.Version}");
        Directory.CreateDirectory(directory);
        if (installed != null && release.Deltas.TryGetValue(installed, out var delta) &&
            release.Manifest is { Sha256: not null, Size: <= PortableManifest.MaxBytes } manifest &&
            appDirectory != null && new DirectoryInfo(appDirectory) is { Name: var name, Parent: { } root } &&
            name.Equals("app", StringComparison.OrdinalIgnoreCase))
        {
            PortableManifest? eligible = null;
            try
            {
                using var data = new MemoryStream();
                await CopyAssetAsync(client, manifest, data, null, token).ConfigureAwait(false);
                CheckHash(manifest.Sha256, Convert.ToHexString(SHA256.HashData(data.ToArray())));
                data.Position = 0;
                var descriptor = PortableManifest.Read(data);
                if (descriptor.Version == release.Version.ToString() && descriptor.BaseVersion == installed.ToString() &&
                    manifest.Name.EndsWith("-win-" + descriptor.Architecture + ".manifest.json", StringComparison.OrdinalIgnoreCase) &&
                    await Task.Run(() => descriptor.MatchesBase(root.FullName, token), token).ConfigureAwait(false))
                    eligible = descriptor;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is
                IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or TaskCanceledException)
            {
                // The full portable ZIP can update independently of optional delta metadata.
            }
            if (eligible != null)
            {
                try { return (await StagePackageAsync(delta, null, manifest.Sha256).ConfigureAwait(false)) with { Delta = eligible }; }
                catch (InvalidDataException) { } // Invalid optional delta, use the verified full ZIP.
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { }
            }
        }
        return await StagePackageAsync(package, release.Checksum, null).ConfigureAwait(false);

        async Task<DownloadedRelease> StagePackageAsync(ReleaseAsset asset, ReleaseAsset? checksum, string? manifestHash)
        {
            var target = Path.Combine(directory, asset.Name);
            string? expected = null;
            if (checksum != null)
            {
                if (checksum.Size > 1024 * 1024) throw new InvalidDataException("Release checksum list exceeds 1 MiB.");
                using var contents = new MemoryStream();
                await CopyAssetAsync(client, checksum, contents, null, token).ConfigureAwait(false);
                var bytes = contents.ToArray();
                CheckHash(checksum.Sha256, Convert.ToHexString(SHA256.HashData(bytes)));
                expected = ReadChecksum(Encoding.UTF8.GetString(bytes), asset.Name,
                    checksum.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));
            }
            using var lease = new FileStream(target + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            if (await TryVerifyCachedAsync(target, asset, expected, manifestHash, progress, token).ConfigureAwait(false) is { } cached)
                return cached;
            // Bind partial bytes to the published content, including when a release asset is replaced.
            var digest = asset.Sha256 ?? expected;
            var part = target + (digest == null ? "" : "." + digest.ToLowerInvariant()) + ".part";
            var validator = part + ".etag";
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    bool resumed;
                    await using (var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        string? etag = digest == null && File.Exists(validator) &&
                            System.Net.Http.Headers.EntityTagHeaderValue.TryParse(File.ReadAllText(validator), out var tag) &&
                            !tag.IsWeak && tag.Tag != "*" ? tag.ToString() : null;
                        if (output.Length > asset.Size || digest == null && etag == null) output.SetLength(0);
                        output.Position = output.Length;
                        resumed = output.Position > 0;
                        if (output.Position < asset.Size)
                            await CopyAssetAsync(client, asset, output, progress, token, etag, digest == null ? validator : null).ConfigureAwait(false);
                    }
                    progress?.Report(new(asset.Size, asset.Size, Verifying: true));
                    try
                    {
                        var hash = await Task.Run(() => UpdatePackage.Validate(part, token, manifestHash), token).ConfigureAwait(false);
                        CheckHash(asset.Sha256, hash);
                        CheckHash(expected, hash);
                        token.ThrowIfCancellationRequested();
                        File.Move(part, target, overwrite: true);
                        PruneOldPackages(profileDirectory, keepVersion: release.Version, removeAtOrBelow: release.Version);
                        return new(target, hash);
                    }
                    catch (InvalidDataException)
                    {
                        File.Delete(part);
                        if (!resumed || attempt != 0) throw;
                    }
                }
            }
            finally
            {
                if (File.Exists(part) && new FileInfo(part).Length == 0) File.Delete(part);
                if (!File.Exists(part)) File.Delete(validator);
            }
        }
    }

    private static async Task<DownloadedRelease?> TryVerifyCachedAsync(string target, ReleaseAsset package,
        string? expectedChecksum, string? manifestHash, IProgress<ReleaseTransferProgress>? progress, CancellationToken token)
    {
        try
        {
            var info = new FileInfo(target);
            if (!info.Exists || info.Length != package.Size) return null;
            progress?.Report(new(package.Size, package.Size, Verifying: true));
            var hash = await Task.Run(() => UpdatePackage.Validate(target, token, manifestHash), token).ConfigureAwait(false);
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
        IProgress<ReleaseTransferProgress>? progress, CancellationToken token, string? etag = null, string? validatorPath = null)
    {
        var url = asset.DownloadUrl;
        long offset = destination.Position;
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            if (!asset.AllowsDownload(url)) throw new InvalidDataException("Untrusted release download URL.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("FileKite-Updater/1");
            if (offset > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
                if (etag != null) request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(
                    System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag));
            }
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out url))
                    throw new InvalidDataException("Invalid release download redirect.");
                continue;
            }
            if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                offset = 0;
                destination.SetLength(0);
                url = asset.DownloadUrl;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.Unit != "bytes" || range.From != offset || range.To != asset.Size - 1 || range.Length != asset.Size ||
                    etag != null && response.Headers.ETag is { } returned && returned.ToString() != etag)
                    throw new InvalidDataException("Invalid release Content-Range.");
            }
            else if (response.StatusCode == HttpStatusCode.OK)
            {
                if (response.Content.Headers.ContentLength is { } fullLength && fullLength != asset.Size)
                    throw new InvalidDataException("Release download size does not match GitHub metadata.");
                offset = 0;
                destination.SetLength(0);
                if (validatorPath != null)
                {
                    File.Delete(validatorPath);
                    if (response.Headers.ETag is { IsWeak: false } strong) File.WriteAllText(validatorPath, strong.ToString());
                }
            }
            else throw new InvalidDataException("Unexpected release download response.");
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size - offset)
                throw new InvalidDataException("Release download size does not match GitHub metadata.");
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            var timer = Stopwatch.StartNew();
            long total = offset;
            progress?.Report(new(total, asset.Size));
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
            if (total != asset.Size) throw new EndOfStreamException("Incomplete release download.");
            return;
        }
        throw new InvalidDataException("Too many release download redirects.");
    }
}
