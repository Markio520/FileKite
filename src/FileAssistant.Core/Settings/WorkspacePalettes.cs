using System.Collections.Frozen;

namespace FileAssistant.Core.Settings;

public readonly record struct PaletteChromeSpec(string Id, bool IsDark, uint ShellArgb, uint ShellBgr, uint BorderBgr);

/// <summary>
/// Canonical 8-palette registry shared across Desktop WinUI, IndexLab, and McpServer WebView2 window shell.
/// </summary>
public static class WorkspacePalettes
{
    public const string DefaultLight = "sand";
    public const string DefaultDark = "charcoal";

    public static FrozenDictionary<string, PaletteChromeSpec> All { get; } = new Dictionary<string, PaletteChromeSpec>(StringComparer.OrdinalIgnoreCase)
    {
        ["sand"] = new("sand", false, 0xFFEEEE_E8u, 0xE8EEEEu, 0xD5DFDEu),
        ["frost"] = new("frost", false, 0xFFEEF3_FAu, 0xFAF3EEu, 0xEEE0D5u),
        ["linen"] = new("linen", false, 0xFFF2EB_E0u, 0xE0EBF2u, 0xC5D4DFu),
        ["studio"] = new("studio", false, 0xFFF4F4_F7u, 0xF7F4F4u, 0xE8E2E2u),
        ["charcoal"] = new("charcoal", true, 0xFF1618_1Du, 0x1D1816u, 0x403531u),
        ["ocean"] = new("ocean", true, 0xFF141B_26u, 0x261B14u, 0x503A2Cu),
        ["forest"] = new("forest", true, 0xFF141B_18u, 0x181B14u, 0x343D2Cu),
        ["espresso"] = new("espresso", true, 0xFF1D19_16u, 0x16191Du, 0x2C323Bu)
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static bool IsValid(string? id) => !string.IsNullOrWhiteSpace(id) && All.ContainsKey(id);

    public static string? NormalizeOrNull(string? id) =>
        !string.IsNullOrWhiteSpace(id) && All.TryGetValue(id.Trim(), out var spec) ? spec.Id : null;

    public static PaletteChromeSpec Resolve(string? id, bool darkFallback) =>
        !string.IsNullOrWhiteSpace(id) && All.TryGetValue(id.Trim(), out var spec)
            ? spec
            : All[darkFallback ? DefaultDark : DefaultLight];
}
