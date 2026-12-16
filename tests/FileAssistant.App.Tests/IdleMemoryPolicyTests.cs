using FileAssistant.App.Bootstrap;

namespace FileAssistant.App.Tests;

public sealed class IdleMemoryPolicyTests
{
    [Fact]
    public void Repeated_hides_do_not_restart_collection_or_bypass_the_working_set_cooldown()
    {
        var policy = new IdleMemoryPolicy();
        Assert.True(policy.TryCollect(0));
        Assert.Equal(6500, policy.SettleDelay(0));
        policy.RecordRelease(6500);
        Assert.Equal(19000, policy.SettleDelay(7500));
        Assert.Equal(6500, policy.SettleDelay(35000));
        Assert.False(policy.TryCollect(59999));
        Assert.True(policy.TryCollect(60000));
    }

    [Fact]
    public void Small_or_recent_journal_commits_do_not_trigger_reclamation()
    {
        var policy = new IdleMemoryPolicy();
        Assert.True(policy.ShouldReclaimAfterSync(10, 40));
        policy.RecordRelease(25000);
        Assert.False(policy.ShouldReclaimAfterSync(144999, 100));
        Assert.False(policy.ShouldReclaimAfterSync(145000, 12));
        Assert.True(policy.ShouldReclaimAfterSync(145000, 32));
    }
}
