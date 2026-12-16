using FileAssistant.Core.Settings;

namespace FileAssistant.App.Features.Settings;

internal static class SettingsInteraction
{
    internal static AppearanceMode PaletteMode(AppearanceMode mode, bool systemLight, bool paletteLight) =>
        mode == AppearanceMode.System && systemLight == paletteLight
            ? AppearanceMode.System
            : paletteLight ? AppearanceMode.Light : AppearanceMode.Dark;

    internal static bool MatchesAction(WheelAction action, string category, string query, string title, string description) =>
        query.Length == 0 ? WheelCatalog.Category(action) == category :
        title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        description.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    internal static string[] ProcessChoices(IEnumerable<(string Name, bool Visible)> processes, IEnumerable<string> excluded) =>
        processes.OrderByDescending(p => p.Visible).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => p.Name).Except(excluded, StringComparer.OrdinalIgnoreCase).Select(name => name + ".exe").ToArray();

    internal static string? ProcessName(string input)
    {
        var value = input.Trim().Trim('"');
        if (value.Length == 0 || value.EndsWith('.') || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var name = ShortcutFocusSettings.CanonicalProcessName(value);
        return string.IsNullOrWhiteSpace(name) || name is "." or ".." ? null : name;
    }
}
