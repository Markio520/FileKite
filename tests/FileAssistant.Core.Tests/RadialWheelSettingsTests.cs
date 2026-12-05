using System.Text.Json;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class RadialWheelSettingsTests
{
    [Fact]
    public void OldProfileStartsWithBlankPagesAndEditingPreservesOtherSlots()
    {
        var wheel = JsonSerializer.Deserialize<AppSettings>("{}")!.Wheel;
        Assert.Equal(2, wheel.Pages.Length);
        Assert.All(wheel.Pages, page => Assert.All(page.Slots, Assert.Null));
        var actions = WheelCatalog.BuiltIns.Take(8).ToArray();
        var changed = wheel.Bind(1, 1, actions[7]).Fill(1, actions[..7]).Swap(1, 0, 7);
        Assert.Null(wheel.Pages[1].Slots[1]);
        Assert.Equal(actions[7], changed.Pages[1].Slots[1]);
        Assert.Equal(actions[0], changed.Pages[1].Slots[7]);
        var smaller = changed with { Count = 4 };
        Assert.Same(smaller, smaller.Bind(1, 7, null));
        var loaded = JsonSerializer.Deserialize<RadialWheelSettings>(JsonSerializer.Serialize(smaller))!.Normalize();
        Assert.Equal(changed.Pages[1].Slots, loaded.Pages[1].Slots);
    }

    [Fact]
    public void MalformedSavedPagesAreRepairedAndPageCountIsBounded()
    {
        var stored = JsonSerializer.Deserialize<AppSettings>("""
            {"Wheel":{"Pages":[null,{"Slots":[{"Id":"unavailable"}]}],"Count":5,"ActivePage":20,"Style":100}}
            """)!.Wheel;
        Assert.Equal(8, stored.Count);
        Assert.Equal(1, stored.ActivePage);
        Assert.Equal(WheelStyle.Petals, stored.Style);
        Assert.All(stored.Pages, page => Assert.All(page.Slots, Assert.Null));
        for (int i = 0; i < 6; i++) stored = stored.AddPage();
        Assert.Equal(5, stored.Pages.Length);
        Assert.Equal(4, stored.ActivePage);
        while (stored.Pages.Length > 1) stored = stored.DeletePage(0);
        Assert.Same(stored, stored.DeletePage(0));
        Assert.Equal(0, stored.ActivePage);
    }

    [Fact]
    public void CustomTriggerValidatesCanonicalizesAndSupportsX2()
    {
        var custom = new RadialWheelSettings { Trigger = WheelTrigger.Custom, CustomTrigger = " alt + ctrl + w " }.Normalize();
        Assert.Equal(WheelTrigger.Custom, custom.Trigger);
        Assert.Equal("Ctrl+Alt+W", custom.CustomTrigger);
        Assert.True(custom.IsKeyboardTrigger);
        Assert.True(custom.TryGetKeyboardChord(out var chord));
        Assert.Equal(3u, chord.Modifiers);
        Assert.Equal((uint)'W', chord.Key);

        var fnKey = new RadialWheelSettings { Trigger = WheelTrigger.Custom, CustomTrigger = "f4" }.Normalize();
        Assert.Equal("F4", fnKey.CustomTrigger);
        Assert.True(fnKey.TryGetKeyboardChord(out var f4));
        Assert.Equal(0u, f4.Modifiers);
        Assert.Equal(0x73u, f4.Key);

        Assert.False(RadialWheelSettings.IsValidCustomTrigger("A"));
        Assert.False(RadialWheelSettings.IsValidCustomTrigger("Shift+A"));
        var bad = new RadialWheelSettings { Trigger = WheelTrigger.Custom, CustomTrigger = "Shift+A" }.Normalize();
        Assert.Equal(RadialWheelSettings.DefaultKeyboardTrigger, bad.CustomTrigger);

        var x2 = new RadialWheelSettings { Trigger = WheelTrigger.X2 }.Normalize();
        Assert.Equal(WheelTrigger.X2, x2.Trigger);
        Assert.False(x2.IsKeyboardTrigger);
        Assert.False(x2.TryGetKeyboardChord(out _));
    }
}
