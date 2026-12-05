namespace FileAssistant.Core.Settings;

public enum PauseDuration { UntilResumed, OneHour, ThisSession }

public sealed record ShortcutFocusSettings
{
    public bool PauseInFullscreen { get; init; } = true;
    public string[] ExcludedProcesses { get; init; } = [];
    public PauseDuration Duration { get; init; }
    public bool ManualPause { get; init; }
    public DateTimeOffset? ResumeAt { get; init; }

    public bool IsManuallyPaused(DateTimeOffset now) => ManualPause &&
        (Duration != PauseDuration.OneHour || ResumeAt > now);

    public ShortcutFocusSettings SetManualPause(bool pause, PauseDuration duration, DateTimeOffset now) =>
        this with { ManualPause = pause, Duration = duration, ResumeAt = pause && duration == PauseDuration.OneHour ? now.AddHours(1) : null };

    public ShortcutFocusSettings OnLoad(DateTimeOffset now)
    {
        var names = (ExcludedProcesses ?? []).Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(CanonicalProcessName).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var state = this with { ExcludedProcesses = names, Duration = Enum.IsDefined(Duration) ? Duration : PauseDuration.UntilResumed };
        return state.ManualPause && (state.Duration == PauseDuration.ThisSession || !state.IsManuallyPaused(now))
            ? state with { ManualPause = false, ResumeAt = null } : state;
    }

    public static string CanonicalProcessName(string name)
    {
        string file = Path.GetFileName(name.Trim());
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }
}
