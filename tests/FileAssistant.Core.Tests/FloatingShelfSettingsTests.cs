using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class FloatingShelfSettingsTests
{
    [Theory]
    [InlineData("""{"Version":1}""")]
    [InlineData("""{"Version":1,"FloatingShelf":{}}""")]
    [InlineData("""{"Version":1,"FloatingShelf":null}""")]
    public void OldProfilesReceiveShelfDefaults(string json)
    {
        var settings = AppPreferences.Parse(json);
        var shelf = settings.FloatingShelf;

        Assert.Equal("Alt+B", settings.Shortcuts.Get(ShortcutAction.FloatingShelf));
        Assert.True(shelf.Enabled);
        Assert.False(shelf.FixedEdge);
        Assert.True(shelf.ShowCount && shelf.AutoCollapse);
        Assert.False(shelf.AutoExpand);
        Assert.False(shelf.RememberReferences);
        Assert.Equal(800, shelf.CollapseDelayMs);
        Assert.True(shelf.AutoClose);
        Assert.Equal(8, shelf.EmptyCloseSeconds);
        Assert.Equal(60, shelf.IdleCollapseSeconds);
        Assert.Equal(ShelfDragTrigger.Alt, shelf.DragTrigger);
        Assert.False(shelf.ShowOnDrag);
        Assert.False(shelf.ShowOnShake);
        Assert.True(shelf.ShowAtEdge);
        Assert.Equal(FloatingShelfDockSide.LastUsed, shelf.DockSide);
        Assert.Equal(FloatingShelfDockSide.Right, shelf.EffectiveDockSide);
        Assert.True(shelf.KeepAfterDrag);
        Assert.True(shelf.PauseWhenGlobalInputPaused);
        Assert.False(shelf.SyncWithStaging);
    }

    [Fact]
    public void LegacyProfileKeepsExplicitGesturesAndCustomShortcuts()
    {
        var settings = AppPreferences.Parse("""
            {"Version":1,"Shortcuts":{"GlobalSearch":"Ctrl+F8"},
             "FloatingShelf":{"FixedEdge":true,"AutoExpand":true,"ShowOnDrag":true,"ShowOnShake":true,"ShowAtEdge":false}}
            """);

        Assert.Equal("Ctrl+F8", settings.Shortcuts.GlobalSearch);
        Assert.Equal("Alt+B", settings.Shortcuts.FloatingShelf);
        var shelf = settings.FloatingShelf;
        Assert.True(shelf.FixedEdge && shelf.AutoExpand && shelf.ShowOnDrag && shelf.ShowOnShake);
        Assert.False(shelf.ShowAtEdge);
        Assert.Equal(ShelfDragTrigger.Alt, shelf.DragTrigger);
    }

    [Fact]
    public void MissingShelfShortcutSkipsChordsAlreadyUsedByLegacyWheelAndWorkspace()
    {
        var settings = AppPreferences.Parse("""
            {"Version":1,"Wheel":{"Trigger":"Custom","CustomTrigger":"alt+b"},
             "Shortcuts":{"Filter":"Alt+Ctrl+B","ToggleWindow":"Shift+Ctrl+B"}}
            """);

        Assert.Equal("Alt+B", settings.Wheel.EffectiveKeyboardTrigger);
        Assert.Equal("Alt+Ctrl+B", settings.Shortcuts.Filter);
        Assert.Equal("Shift+Ctrl+B", settings.Shortcuts.ToggleWindow);
        Assert.True(ShortcutChord.TryParse(settings.Shortcuts.FloatingShelf, out var key));
        Assert.False(settings.Wheel.UsesChord(key));
        Assert.True(settings.Shortcuts.UsesGlobalChord(key));
        Assert.Contains(ShortcutAction.FloatingShelf, ShortcutBindings.GlobalActions);
        AppPreferences.Validate(settings);
    }

    [Theory]
    [InlineData("B")]
    [InlineData("F14")]
    [InlineData("Alt+Space")]
    [InlineData("Shift+Ctrl+F")]
    [InlineData("ctrl+f")]
    [InlineData("alt+q")]
    public void RecordingRejectsBareKeysAndCollisionsWithOtherShortcutsOrWheel(string chord)
    {
        var settings = new AppSettings
        {
            Wheel = new() { Trigger = WheelTrigger.AltQ },
            Shortcuts = new ShortcutBindings().With(ShortcutAction.FloatingShelf, chord)
        };

        Assert.Throws<ArgumentException>(() => AppPreferences.Validate(settings));
    }

    [Fact]
    public void AnExplicitShelfShortcutCannotBeSilentlyReplacedByACustomWheelTrigger()
    {
        Assert.Throws<ArgumentException>(() => AppPreferences.Parse("""
            {"Version":1,"Shortcuts":{"FloatingShelf":"Alt+B"},"Wheel":{"Trigger":"Custom","CustomTrigger":"alt+b"}}
            """));
    }

    [Fact]
    public void InvalidTimeoutsAndStoredDockSidesFallBackIndividually()
    {
        var shelf = AppPreferences.Parse("""
            {"Version":1,"FloatingShelf":{"AutoClose":false,"EmptyCloseSeconds":0,"IdleCollapseSeconds":12,
            "DockSide":44,"LastDockSide":"LastUsed","DragTrigger":999}}
            """).FloatingShelf;

        Assert.False(shelf.AutoClose);
        Assert.Equal(ShelfDragTrigger.Alt, shelf.DragTrigger);
        Assert.Equal(8, shelf.EmptyCloseSeconds);
        Assert.Equal(60, shelf.IdleCollapseSeconds);
        Assert.Equal(FloatingShelfDockSide.LastUsed, shelf.DockSide);
        Assert.Equal(FloatingShelfDockSide.Right, shelf.LastDockSide);
    }

    [Theory]
    [InlineData(ShelfDragTrigger.Shift)]
    [InlineData(ShelfDragTrigger.RightButton)]
    [InlineData(ShelfDragTrigger.Off)]
    public async Task ShelfUpdatesNotifyAndRoundTripThroughExistingSettingsStore(ShelfDragTrigger trigger)
    {
        var store = new SettingsStore();
        var preferences = new AppPreferences(store);
        await preferences.LoadAsync();
        var expected = new FloatingShelfSettings
        {
            Enabled = false,
            FixedEdge = true,
            DockMonitor = "Display2",
            DockHeightRatio = .27,
            AutoExpand = false,
            AutoCollapse = false,
            ShowCount = false,
            CollapseDelayMs = 1500,
            RememberReferences = true,
            AutoClose = false,
            EmptyCloseSeconds = 20,
            IdleCollapseSeconds = 180,
            DragTrigger = trigger,
            ShowOnDrag = false,
            ShowOnShake = false,
            ShowAtEdge = false,
            DockSide = FloatingShelfDockSide.LastUsed,
            LastDockSide = FloatingShelfDockSide.Left,
            KeepAfterDrag = false,
            PauseWhenGlobalInputPaused = false,
            SyncWithStaging = true
        };
        FloatingShelfSettings? notified = null;
        preferences.Changed += (_, _) => notified = preferences.Current.FloatingShelf;

        await preferences.UpdateAsync(s => s with
        {
            FloatingShelf = expected,
            Shortcuts = s.Shortcuts.With(ShortcutAction.FloatingShelf, "Ctrl+Alt+F9")
        });
        var reopened = new AppPreferences(store);
        await reopened.LoadAsync();

        Assert.Equal(expected, notified);
        Assert.Equal(expected, reopened.Current.FloatingShelf);
        Assert.Equal("Ctrl+Alt+F9", reopened.Current.Shortcuts.Get(ShortcutAction.FloatingShelf));
        Assert.Equal(FloatingShelfDockSide.Left, reopened.Current.FloatingShelf.EffectiveDockSide);
        Assert.DoesNotContain(nameof(FloatingShelfSettings.EffectiveDockSide), store.Document);
        Assert.Equal(AppearanceMode.Light, reopened.Current.Mode);
    }

    [Fact]
    public void InvalidEdgePositionAndDelayAreNormalized()
    {
        var value = new AppSettings { FloatingShelf = new() { DockHeightRatio = -2, CollapseDelayMs = 99 } };
        Assert.Equal(.5, value.FloatingShelf.DockHeightRatio);
        Assert.Equal(800, value.FloatingShelf.CollapseDelayMs);
    }

    private sealed class SettingsStore : ISettingsStore
    {
        public string Document { get; private set; } = """{"Version":1,"Mode":"Light"}""";

        public Task<string?> ReadAsync() => Task.FromResult<string?>(Document);

        public Task WriteAsync(string contents)
        {
            Document = contents;
            return Task.CompletedTask;
        }
    }
}
