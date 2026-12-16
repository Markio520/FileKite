using FileAssistant.App.Features.Settings;
using FileAssistant.Core.Settings;

namespace FileAssistant.App.Tests;

public sealed class SettingsInteractionTests
{
    [Theory]
    [InlineData(true, true, AppearanceMode.System)]
    [InlineData(false, false, AppearanceMode.System)]
    [InlineData(true, false, AppearanceMode.Dark)]
    [InlineData(false, true, AppearanceMode.Light)]
    public void Following_system_persists_for_matching_palettes(bool systemLight, bool paletteLight, AppearanceMode expected)
    {
        Assert.Equal(expected, SettingsInteraction.PaletteMode(AppearanceMode.System, systemLight, paletteLight));
    }

    [Fact]
    public void Library_query_crosses_all_tabs_but_blank_query_stays_on_active_tab()
    {
        foreach (var action in new WheelAction[] { new("fk-search"), new("file"), new("key-demo") })
        {
            Assert.True(SettingsInteraction.MatchesAction(action, "filekite", "PIN", "Pinned", ""));
            Assert.True(SettingsInteraction.MatchesAction(action, "filekite", "pin", "Other", "Pinned description"));
            Assert.Equal(WheelCatalog.Category(action) == "filekite", SettingsInteraction.MatchesAction(action, "filekite", "", "Other", ""));
        }
    }

    [Fact]
    public void Visible_window_processes_are_first_and_exclusions_are_case_insensitive()
    {
        var names = SettingsInteraction.ProcessChoices([("agent", false), ("player", true),
            ("Player", false), ("studio", true)], ["STUDIO"]);
        Assert.Equal(new[] { "player.exe", "agent.exe" }, names);
        Assert.Equal("my.game", SettingsInteraction.ProcessName(" my.game.EXE "));
        Assert.Null(SettingsInteraction.ProcessName(".exe"));
        Assert.Null(SettingsInteraction.ProcessName("*.exe"));
        Assert.Null(SettingsInteraction.ProcessName(@"D:\game.exe"));
    }
}
