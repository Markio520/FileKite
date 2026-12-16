using FileAssistant.Core.Features.FloatingShelf;

namespace FileAssistant.Core.Tests;

public sealed class FloatingShelfIndicatorTests
{
    [Theory]
    [InlineData(0, true, false, false, 10, 46, null, false)]
    [InlineData(0, true, true, false, 18, 46, null, false)]
    [InlineData(0, true, true, true, 30, 62, "+", false)]
    [InlineData(1, true, false, false, 24, 54, "1", true)]
    [InlineData(200, true, true, false, 28, 54, "200", true)]
    [InlineData(200, true, false, true, 30, 62, "200", true)]
    [InlineData(200, false, false, false, 10, 46, null, false)]
    [InlineData(200, false, true, false, 18, 46, null, false)]
    [InlineData(200, false, false, true, 30, 62, "+", false)]
    public void HandleFitsStateWithoutShowingZeroOrHiddenCounts(int count, bool showCount, bool hovered,
        bool dropping, int width, int height, string? label, bool dot)
    {
        Assert.Equal(new FloatingShelfIndicator(width, height, label, dot),
            FloatingShelfIndicator.Resolve(count, showCount, hovered, dropping));
    }
}
