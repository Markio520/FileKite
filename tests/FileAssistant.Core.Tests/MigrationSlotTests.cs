using FileAssistant.Core.Engines;

namespace FileAssistant.Core.Tests;

public class MigrationSlotTests
{
    [Fact]
    public async Task MigrationDrainsActiveWorkAndRetainsExclusivityAcrossLimitChanges()
    {
        var slots = new BatchExecutionSlots(2);
        using var first = await slots.EnterAsync(default);
        var migration = slots.EnterExclusiveAsync(default).AsTask();
        var second = slots.EnterAsync(default).AsTask();
        Assert.False(migration.IsCompleted);
        Assert.False(second.IsCompleted);
        first.Dispose();
        using var lease = await migration.WaitAsync(TimeSpan.FromSeconds(5));
        slots.SetMaximum(8);
        Assert.False(second.IsCompleted);
        lease.Dispose();
        using var resumed = await second.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CancellingQueuedMigrationReopensRemainingCapacity()
    {
        var slots = new BatchExecutionSlots(2);
        using var first = await slots.EnterAsync(default);
        using var cancel = new CancellationTokenSource();
        var migration = slots.EnterExclusiveAsync(cancel.Token).AsTask();
        var second = slots.EnterAsync(default).AsTask();
        Assert.False(second.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => migration);
        using var resumed = await second.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
