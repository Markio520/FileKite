using System.Text.Json;
using FileAssistant.Core;
using FileAssistant.Core.Settings;

namespace FileAssistant.McpServer;

internal sealed record WorkbenchAppearance(string Mode, string Palette, string AppIcon);

internal sealed record WorkbenchProfile(string ProfileDirectory, string DefaultProfileDirectory)
{
    internal static string DefaultDirectory => AppProfile.Directory;
    public bool ProfileMismatch => !string.Equals(ProfileDirectory, DefaultProfileDirectory, StringComparison.OrdinalIgnoreCase);

    internal static WorkbenchProfile Resolve(string path) => new(Normalize(path), Normalize(DefaultDirectory));

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal int ContentLimit()
    {
        var value = ReadProperty(ReadSettings("settings-v6.json"), "ContentLimitMB");
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var limit) && limit is 0 or 20 or 50 or 200
            ? limit : new AppSettings().ContentLimitMB;
    }

    internal WorkbenchAppearance ReadAppearance()
    {
        var defaults = new AppSettings();
        var primary = ReadSettings("settings.json");
        var desktop = ReadSettings("settings-v6.json");
        var mode = ReadMode(primary) ?? ReadMode(desktop) ?? defaults.Mode;
        var palette = ReadPalette(primary) ?? ReadPalette(desktop) ?? defaults.Palette;
        var icon = ReadString(primary, "appIcon") ?? ReadString(desktop, "appIcon");
        return new(mode.ToString().ToLowerInvariant(), palette, icon == null ? defaults.AppIcon : AppIconCatalog.Normalize(icon));
    }

    internal LocalLlmSettings ReadLocalLlm()
    {
        var desktop = ReadSettings("settings-v6.json");
        var primary = ReadSettings("settings.json");
        var node = ReadProperty(desktop, "LocalLlm");
        if (node.ValueKind != JsonValueKind.Object) node = ReadProperty(primary, "LocalLlm");
        if (node.ValueKind != JsonValueKind.Object) return new LocalLlmSettings().Normalize();
        try
        {
            var parsed = JsonSerializer.Deserialize<LocalLlmSettings>(node.GetRawText(), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return (parsed ?? new LocalLlmSettings()).Normalize();
        }
        catch (JsonException)
        {
            return new LocalLlmSettings().Normalize();
        }
    }

    private JsonElement ReadSettings(string file)
    {
        try
        {
            using var input = File.Open(Path.Combine(ProfileDirectory, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length > 1024 * 1024) return default;
            using var document = JsonDocument.Parse(input);
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return default;
        }
    }

    private static JsonElement ReadProperty(JsonElement settings, string name)
    {
        if (settings.ValueKind == JsonValueKind.Object)
            foreach (var property in settings.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }

    private static string? ReadString(JsonElement settings, string name) => ReadProperty(settings, name) is { ValueKind: JsonValueKind.String } property
        ? property.GetString() : null;

    private static AppearanceMode? ReadMode(JsonElement settings)
    {
        var mode = ReadProperty(settings, "mode");
        if (mode.ValueKind == JsonValueKind.Number && mode.TryGetInt32(out var number) && Enum.IsDefined((AppearanceMode)number))
            return (AppearanceMode)number;
        return mode.ValueKind == JsonValueKind.String && Enum.TryParse<AppearanceMode>(mode.GetString(), true, out var value) && Enum.IsDefined(value)
            ? value : null;
    }

    private static string? ReadPalette(JsonElement settings) =>
        WorkspacePalettes.NormalizeOrNull(ReadString(settings, "palette"));
}
