using System.Text.Json;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class ShortcutFocusSettingsTests
{
    [Fact]
    public void ExistingProfilesEnableFullscreenProtectionWithoutPausingOrExcludingApps()
    {
        var settings = AppPreferences.Parse("""{"Version":1}""").ShortcutFocus;
        Assert.True(settings.PauseInFullscreen);
        Assert.Empty(settings.ExcludedProcesses);
        Assert.False(settings.IsManuallyPaused(DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(PauseDuration.UntilResumed, true)]
    [InlineData(PauseDuration.OneHour, true)]
    [InlineData(PauseDuration.ThisSession, false)]
    public void ReloadPreservesOnlyPausesThatOutliveTheProcess(PauseDuration duration, bool remains)
    {
        var now = DateTimeOffset.UtcNow;
        var focus = new ShortcutFocusSettings { ExcludedProcesses = ["Player.EXE", "player", "  ", @"C:\Apps\Studio.exe"] }
            .SetManualPause(true, duration, now);
        var restored = AppPreferences.Parse(JsonSerializer.Serialize(new AppSettings { ShortcutFocus = focus }, AppPreferences.JsonOptions)).ShortcutFocus;
        Assert.Equal(remains, restored.IsManuallyPaused(now));
        Assert.Equal(["Player", "Studio"], restored.ExcludedProcesses);
        if (duration == PauseDuration.OneHour)
        {
            Assert.True(restored.IsManuallyPaused(now.AddHours(1).AddTicks(-1)));
            Assert.False(restored.IsManuallyPaused(now.AddHours(1)));
            Assert.False(restored.OnLoad(now.AddHours(2)).ManualPause);
        }
    }
}
