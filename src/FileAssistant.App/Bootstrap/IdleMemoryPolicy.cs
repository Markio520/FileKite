namespace FileAssistant.App.Bootstrap;

// Monotonic time. Startup and short foreground visits share these deadlines.
internal sealed class IdleMemoryPolicy
{
    private long? lastCollection;
    private long? lastWorkingSetRelease;

    public bool TryCollect(long now)
    {
        if (lastCollection is long previous && now - previous < 60_000) return false;
        lastCollection = now;
        return true;
    }

    public bool ShouldReclaimAfterSync(long now, double privateMb) =>
        privateMb >= 32 && (lastWorkingSetRelease is not long previous || now - previous >= 120_000);

    public int SettleDelay(long now) => lastWorkingSetRelease is long previous
        ? (int)Math.Max(6500, 20_000 - (now - previous)) : 6500;

    public void RecordRelease(long now) => lastWorkingSetRelease = now;
}
