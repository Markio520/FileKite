namespace FileAssistant.Core.Features.FloatingShelf;

/// <summary>One layout for the native window bounds and the visible handle, in DIP.</summary>
public readonly record struct FloatingShelfIndicator(int Width, int Height, string? Label, bool ShowDot)
{
    public const int Radius = 10;

    public static FloatingShelfIndicator Resolve(int count, bool showCount, bool hovered, bool dropping)
    {
        bool numbered = count > 0 && showCount;
        string? label = numbered ? count.ToString("N0") : dropping ? "+" : null;
        if (dropping) return new(30, 62, label, numbered);
        return numbered ? new(hovered ? 28 : 24, 54, label, true)
            : new(hovered ? 18 : 10, 46, null, false);
    }
}
