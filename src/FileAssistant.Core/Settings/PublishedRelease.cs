using System.Text.Json;

namespace FileAssistant.Core.Settings;

public sealed record PublishedRelease(Version Version, Uri Page, string Notes)
{
    public static PublishedRelease? Parse(JsonElement release, Uri releasesPage)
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
        return new(version, page, notes.Length <= 7000 ? notes : notes[..7000] + "…");

        bool IsTrue(string name) => release.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.True;
        string? ReadString(string name) => release.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String
            ? item.GetString() : null;
    }

    public bool IsNewerThan(string installed) => ReadVersion(installed) is { } current && Version > current;

    public bool ShouldRemind(string installed, string? skipped) => IsNewerThan(installed) && Version != ReadVersion(skipped);

    private static Version? ReadVersion(string? text)
    {
        if (!Version.TryParse(text?.Trim().TrimStart('v', 'V'), out var version)) return null;
        return version.Revision > 0 ? version : new(version.Major, version.Minor, Math.Max(0, version.Build));
    }
}
