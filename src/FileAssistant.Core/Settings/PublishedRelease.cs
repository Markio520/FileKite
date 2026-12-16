using System.Runtime.InteropServices;
using System.Text.Json;

namespace FileAssistant.Core.Settings;

public sealed record PublishedRelease(Version Version, Uri Page, string Notes)
{
    public ReleaseAsset? Package { get; private init; }
    public ReleaseAsset? Manifest { get; private init; }
    public IReadOnlyDictionary<Version, ReleaseAsset> Deltas { get; private init; } = new Dictionary<Version, ReleaseAsset>();
    public ReleaseAsset? Checksum { get; private init; }

    public static PublishedRelease? Parse(JsonElement release, Uri releasesPage, Architecture? architecture = null)
    {
        if (release.ValueKind != JsonValueKind.Object || IsTrue("draft") || IsTrue("prerelease") ||
            ReadVersion(ReadString("tag_name")) is not { } version)
            return null;

        var page = releasesPage;
        if (Uri.TryCreate(ReadString("html_url"), UriKind.Absolute, out var link) &&
            link.Scheme == Uri.UriSchemeHttps && link.IsDefaultPort && link.UserInfo.Length == 0 &&
            link.Host.Equals(releasesPage.Host, StringComparison.OrdinalIgnoreCase) &&
            link.AbsolutePath.StartsWith(releasesPage.AbsolutePath.TrimEnd('/') + "/tag/", StringComparison.OrdinalIgnoreCase))
            page = link;

        var notes = ReadString("body")?.Trim() ?? string.Empty;
        var result = new PublishedRelease(version, page, notes.Length <= 7000 ? notes : notes[..7000] + "…");
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return result;

        var arch = (architecture ?? RuntimeInformation.ProcessArchitecture) switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            _ => null
        };
        if (arch is null) return result;
        var tag = ReadString("tag_name")!;
        var versionText = tag.TrimStart('v', 'V');
        string[] packageNames = [$"FileKite-v{versionText}-win-{arch}.zip", $"FileKite-{versionText}-win-{arch}.zip"];
        var available = assets.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object)
            .ToLookup(a => StringProperty(a, "name") ?? "", StringComparer.OrdinalIgnoreCase);

        ReleaseAsset? ReadAsset(string name)
        {
            var matches = available[name].Take(2).ToArray();
            if (matches.Length != 1) return null;
            var item = matches[0];
            var fileName = StringProperty(item, "name")!;
            if (!Uri.TryCreate(StringProperty(item, "browser_download_url"), UriKind.Absolute, out var uri) ||
                !ReleaseAsset.IsProjectDownload(uri, tag, fileName) ||
                !item.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
                !size.TryGetInt64(out var bytes) || bytes <= 0) return null;
            var digest = StringProperty(item, "digest");
            if (digest is not null && (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit))) return null;
            return new(fileName, uri, bytes, digest?[7..]);
        }

        ReleaseAsset? package = null;
        foreach (var candidate in packageNames)
        {
            if (!available.Contains(candidate)) continue;
            package = ReadAsset(candidate);
            if (package is not null) break;
            return result;
        }
        if (package is null) return result;
        string stem = Path.GetFileNameWithoutExtension(package.Name);
        var deltas = new Dictionary<Version, ReleaseAsset>();
        string prefix = stem + ".from-v";
        foreach (var group in available)
        {
            var name = group.Key;
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Length <= prefix.Length + 4 || !Version.TryParse(name[prefix.Length..^4], out var from) ||
                from >= version || from.Build < 0 || from.ToString(3) != name[prefix.Length..^4] || ReadAsset(name) is not { Sha256: not null } asset) continue;
            deltas[from] = asset;
        }
        result = result with { Manifest = ReadAsset(stem + ".manifest.json"), Deltas = deltas };
        string[] checksums = [package.Name + ".sha256", Path.ChangeExtension(package.Name, ".sha256"), "SHA256SUMS.txt", "SHA256SUMS"];
        foreach (var name in checksums)
        {
            if (!available.Contains(name)) continue;
            // A declared checksum that cannot be downloaded must never silently downgrade verification.
            return ReadAsset(name) is { } checksum ? result with { Package = package, Checksum = checksum } : result;
        }
        return result with { Package = package };

        bool IsTrue(string name) => release.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.True;
        string? ReadString(string name) => StringProperty(release, name);
    }

    private static string? StringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    public bool IsNewerThan(string installed) => ReadVersion(installed) is { } current && Version > current;

    public bool ShouldRemind(string installed, string? skipped) => IsNewerThan(installed) && Version != ReadVersion(skipped);

    private static Version? ReadVersion(string? text)
    {
        if (!Version.TryParse(text?.Trim().TrimStart('v', 'V'), out var version)) return null;
        return version.Revision > 0 ? version : new(version.Major, version.Minor, Math.Max(0, version.Build));
    }
}

public sealed record ReleaseAsset(string Name, Uri DownloadUrl, long Size, string? Sha256)
{
    internal static bool IsProjectDownload(Uri link, string tag, string fileName) =>
        IsSecure(link) && link.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        link.AbsolutePath.Equals($"/Markio520/FileKite/releases/download/{tag}/{fileName}", StringComparison.OrdinalIgnoreCase) &&
        link.Query.Length == 0;

    public bool AllowsDownload(Uri link) => IsSecure(link) && (link == DownloadUrl ||
        link.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com");

    private static bool IsSecure(Uri link) => link.IsAbsoluteUri && link.Scheme == Uri.UriSchemeHttps &&
        link.IsDefaultPort && link.UserInfo.Length == 0 && link.Fragment.Length == 0;
}
