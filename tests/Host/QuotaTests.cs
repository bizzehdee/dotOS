using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sched;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>Hierarchical quotas (#38): carving, refusal, return on death, and refunds after death.</summary>
public sealed class QuotaTests
{
    private const ulong Memory = 1 << 20;

    private static Quota Root(out CapabilityTable table, out SchedGroup group)
    {
        table = new CapabilityTable(4, 100);
        group = new SchedGroup("root", 1024);
        return Quota.CreateRoot(Memory, 10, table, group);
    }

    [Fact]
    public void CarvingTakesExactlyWhatItGives()
    {
        var root = Root(out var table, out var group);
        var childTable = new CapabilityTable(4, 4096);
        var childGroup = new SchedGroup("child", 0);
        Assert.Equal(Status.Ok, root.TryCarve(1000, 3, 20, 100, childTable, childGroup, out var child));

        Assert.Equal(Memory - 1000, root.MemoryLimit);
        Assert.Equal(7UL, root.ThreadLimit);
        Assert.Equal(80u, root.CapabilityLimit);
        Assert.Equal(80u, table.Limit);
        Assert.Equal(924u, group.Weight);
        Assert.Equal(1000UL, child.MemoryLimit);
        Assert.Equal(20u, childTable.Limit);
        Assert.Equal(100u, childGroup.Weight);
    }

    [Theory]
    [InlineData(Memory + 1, 1u, 1u, 1u)]     // memory
    [InlineData(1UL, 11u, 1u, 1u)]           // threads
    [InlineData(1UL, 1u, 101u, 1u)]          // capabilities
    [InlineData(1UL, 1u, 1u, 1024u)]         // weight: the creator keeps at least 1
    public void CarvingMoreThanIsLeftIsRefusedAndChangesNothing(ulong memory, uint threads, uint capabilities, uint weight)
    {
        var root = Root(out var table, out var group);
        Assert.Equal(Status.QuotaExceeded, root.TryCarve(memory, threads, capabilities, weight, new CapabilityTable(4, 4096), new SchedGroup("c", 0), out var child));
        Assert.Null(child);
        Assert.Equal(Memory, root.MemoryLimit);
        Assert.Equal(10UL, root.ThreadLimit);
        Assert.Equal(100u, table.Limit);
        Assert.Equal(1024u, group.Weight);
    }

    [Fact]
    public void ChargesStopAtTheLimitAndRefundsReturn()
    {
        var root = Root(out _, out _);
        Assert.True(root.TryCharge(Memory - 10, 10));
        Assert.False(root.TryCharge(11, 0));
        Assert.False(root.TryCharge(0, 1));
        root.Refund(Memory - 10, 10);
        Assert.Equal(0UL, root.MemoryUsed);
        Assert.Equal(0UL, root.ThreadsUsed);
    }

    [Fact]
    public void ThePeakStaysWhenTheUseGoesDown()
    {
        var root = Root(out var table, out _);
        Assert.True(root.TryCharge(500, 4));
        Assert.True(root.TryCharge(300, 1));
        root.Refund(700, 5);
        Assert.False(root.TryCharge(Memory, 0));        // what was refused was never in use
        root.TryCarve(1000, 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out _);

        var quota = root.Describe();
        Assert.Equal(100UL, quota.MemoryUsed);
        Assert.Equal(800UL, quota.MemoryPeak);
        Assert.Equal(0UL, quota.ThreadsUsed);
        Assert.Equal(5UL, quota.ThreadsPeak);
        Assert.Equal(table.Peak, (uint)quota.CapabilitiesPeak);
    }

    [Fact]
    public void DeathReturnsTheUnusedPartAndLaterRefundsFollow()
    {
        var root = Root(out var table, out var group);
        root.TryCarve(1000, 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        Assert.True(child.TryCharge(400, 1));          // an object that will outlive the child

        child.Die();
        Assert.Equal(Memory - 400, root.MemoryLimit);
        Assert.Equal(9UL, root.ThreadLimit);
        Assert.Equal(100u, table.Limit);
        Assert.Equal(1024u, group.Weight);
        Assert.False(child.TryCharge(1, 0));

        child.Refund(400, 1);
        Assert.Equal(Memory, root.MemoryLimit);
        Assert.Equal(10UL, root.ThreadLimit);
    }

    [Fact]
    public void RefundsSkipDeadAncestors()
    {
        var root = Root(out _, out _);
        root.TryCarve(1000, 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        child.TryCarve(500, 1, 5, 10, new CapabilityTable(4, 4096), new SchedGroup("grandchild", 0), out var grandchild);
        Assert.True(grandchild.TryCharge(200, 0));

        grandchild.Die();
        child.Die();
        Assert.Equal(Memory - 200, root.MemoryLimit);
        grandchild.Refund(200, 0);
        Assert.Equal(Memory, root.MemoryLimit);
    }

    [Fact]
    public void ADeadQuotaGivesNothing()
    {
        var root = Root(out _, out _);
        root.TryCarve(1000, 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        child.Die();
        Assert.Equal(Status.QuotaExceeded, child.TryCarve(1, 1, 1, 1, new CapabilityTable(4, 4096), new SchedGroup("g", 0), out _));
    }
}
