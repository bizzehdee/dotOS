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

    private static MemoryTerms Upto(ulong limit) => new(limit, 0, 0);

    private static Quota Child(Quota parent, ulong limit, ulong guaranteed = 0, ulong headroom = 0)
    {
        // Of the rest a part, so that it can have children too.
        var status = parent.TryCarve(new MemoryTerms(limit, guaranteed, headroom), parent.ThreadLimit / 2, parent.CapabilityLimit / 4, parent.Group.Weight / 2,
            new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        Assert.Equal(Status.Ok, status);
        return child;
    }

    [Fact]
    public void CarvingTakesExactlyWhatItGives()
    {
        var root = Root(out var table, out var group);
        var childTable = new CapabilityTable(4, 4096);
        var childGroup = new SchedGroup("child", 0);
        Assert.Equal(Status.Ok, root.TryCarve(Upto(1000), 3, 20, 100, childTable, childGroup, out var child));

        Assert.Equal(Memory, root.MemoryLimit);         // a ceiling sets nothing aside (#257)
        Assert.Equal(0UL, root.MemoryCommitted);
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
        Assert.Equal(Status.QuotaExceeded, root.TryCarve(Upto(memory), threads, capabilities, weight, new CapabilityTable(4, 4096), new SchedGroup("c", 0), out var child));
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
        root.TryCarve(Upto(1000), 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out _);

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
        root.TryCarve(Upto(1000), 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        Assert.True(child.TryCharge(400, 1));          // an object that will outlive the child

        child.Die();
        Assert.Equal(400UL, root.MemoryCommitted);
        Assert.Equal(9UL, root.ThreadLimit);
        Assert.Equal(100u, table.Limit);
        Assert.Equal(1024u, group.Weight);
        Assert.False(child.TryCharge(1, 0));

        child.Refund(400, 1);
        Assert.Equal(0UL, root.MemoryCommitted);
        Assert.Equal(10UL, root.ThreadLimit);
    }

    [Fact]
    public void RefundsSkipDeadAncestors()
    {
        var root = Root(out _, out _);
        root.TryCarve(Upto(1000), 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        child.TryCarve(Upto(500), 1, 5, 10, new CapabilityTable(4, 4096), new SchedGroup("grandchild", 0), out var grandchild);
        Assert.True(grandchild.TryCharge(200, 0));

        grandchild.Die();
        child.Die();
        Assert.Equal(200UL, root.MemoryCommitted);
        grandchild.Refund(200, 0);
        Assert.Equal(0UL, root.MemoryCommitted);
    }

    [Fact]
    public void ADeadQuotaGivesNothing()
    {
        var root = Root(out _, out _);
        root.TryCarve(Upto(1000), 3, 20, 100, new CapabilityTable(4, 4096), new SchedGroup("child", 0), out var child);
        child.Die();
        Assert.Equal(Status.QuotaExceeded, child.TryCarve(Upto(1), 1, 1, 1, new CapabilityTable(4, 4096), new SchedGroup("g", 0), out _));
    }

    [Fact]
    public void LimitsMayAddUpToMoreThanThereIsButUseMayNot()
    {
        var root = Root(out _, out _);
        var first = Child(root, Memory);
        var second = Child(root, Memory);
        Assert.True(first.TryCharge(Memory - 100, 0));
        Assert.Equal(100UL, second.Describe().MemoryAvailable);
        Assert.False(second.TryCharge(101, 0));
        Assert.True(second.TryCharge(100, 0));
        Assert.Equal(Memory, root.MemoryCommitted);

        first.Refund(Memory - 100, 0);
        Assert.True(second.TryCharge(Memory - 100, 0));
    }

    [Fact]
    public void NobodyCanTakeWhatIsGuaranteed()
    {
        var root = Root(out _, out _);
        var service = Child(root, 2000, guaranteed: 1000);
        var app = Child(root, Memory);
        Assert.Equal(1000UL, root.MemoryCommitted);
        Assert.False(app.TryCharge(Memory - 999, 0));
        Assert.True(app.TryCharge(Memory - 1000, 0));
        Assert.False(root.TryCharge(1, 0));

        // All of it, and no more: the rest was never promised.
        Assert.Equal(1000UL, service.Describe().MemoryAvailable);
        Assert.True(service.TryCharge(1000, 0));
        Assert.False(service.TryCharge(1, 0));
        Assert.Equal(Memory, root.MemoryCommitted);

        // What the service stops using stays its own.
        service.Refund(1000, 0);
        Assert.False(app.TryCharge(1, 0));
    }

    [Fact]
    public void AGuaranteeIsOnlyForItsOwnUse()
    {
        var root = Root(out _, out _);
        var service = Child(root, Memory, guaranteed: 1000);
        var started = Child(service, Memory);
        Assert.False(started.TryCharge(Memory - 999, 0));
        Assert.True(started.TryCharge(Memory - 1000, 0));
        Assert.True(service.TryCharge(1000, 0));
    }

    [Fact]
    public void AGuaranteeThatDoesNotFitIsRefused()
    {
        var root = Root(out var table, out _);
        Child(root, Memory, guaranteed: Memory - 500);
        var status = root.TryCarve(new MemoryTerms(Memory, 501, 0), 1, 5, 10, new CapabilityTable(4, 4096), new SchedGroup("c", 0), out _);
        Assert.Equal((Status.QuotaExceeded, Memory - 500, 75u), (status, root.MemoryCommitted, table.Limit));
        Assert.Equal(Status.QuotaExceeded, root.TryCarve(new MemoryTerms(100, 101, 0), 1, 5, 10, new CapabilityTable(4, 4096), new SchedGroup("c", 0), out _));
    }

    [Fact]
    public void TheGuaranteeOfADeadProcessIsFreeAndWhatOutlivesItIsNot()
    {
        var root = Root(out _, out _);
        var service = Child(root, 2000, guaranteed: 1000);
        Assert.True(service.TryCharge(300, 0));
        service.Die();
        Assert.Equal((300UL, 0UL), (root.MemoryCommitted, service.Describe().MemoryAvailable));
        service.Refund(300, 0);
        Assert.Equal(0UL, root.MemoryCommitted);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(200UL)]           // a child that asks for less leaves as much as its creator
    public void HeadroomStaysFreeForOthers(ulong asked)
    {
        var root = Root(out _, out _);
        var app = Child(root, Memory, headroom: 500);
        Assert.Equal(Memory - 500, app.Describe().MemoryAvailable);
        Assert.False(app.TryCharge(Memory - 499, 0));
        var started = Child(app, Memory, headroom: asked);
        Assert.True(started.TryCharge(Memory - 500, 0));
        Assert.False(app.TryCharge(1, 0));

        var service = Child(root, 1000, guaranteed: 400);           // one that starts again finds room
        Assert.True(service.TryCharge(500, 0));
    }

    [Fact]
    public void AnAbsurdHeadroomTakesNothing()
    {
        var root = Root(out _, out _);
        var app = Child(root, Memory, headroom: ulong.MaxValue);
        Assert.Equal(0UL, app.Describe().MemoryAvailable);
        Assert.False(app.TryCharge(1, 0));
        Assert.False(app.TryCharge(ulong.MaxValue, 0));
        Assert.True(root.TryCharge(Memory, 0));
    }

    [Fact]
    public void AMoveNeedsNoRoomTwice()
    {
        var root = Root(out _, out _);
        var from = Child(root, Memory);
        var to = Child(root, Memory);
        Assert.True(from.TryCharge(Memory - 10, 0));
        Assert.False(to.TryCharge(Memory - 10, 0));
        Assert.True(to.TryCharge(Memory - 10, 0, from));
        Assert.False(to.TryCharge(1, 0));               // in the middle of it nobody gets more
        from.Refund(Memory - 10, 0);
        Assert.Equal(Memory - 10, root.MemoryCommitted);
        Assert.True(from.TryCharge(10, 0));
    }

    [Fact]
    public void AnAppGetsItsMemoryBackWhenTheHeadroomIsGone()
    {
        var root = Root(out _, out _);
        var service = Child(root, Memory);
        var app = Child(root, Memory, headroom: 500);
        Assert.True(app.TryCharge(300, 0));
        Assert.True(service.TryCharge(300, 0, app));
        app.Refund(300, 0);
        Assert.True(service.TryCharge(Memory - 300, 0));
        Assert.False(app.TryCharge(1, 0));

        Assert.True(app.TryCharge(300, 0, service));
        service.Refund(300, 0);
        Assert.Equal((300UL, Memory), (app.MemoryUsed, root.MemoryCommitted));
    }

    [Fact]
    public void AMoveOutOfAGuaranteeFreesNothingToCountOn()
    {
        var root = Root(out _, out _);
        var service = Child(root, Memory, guaranteed: 1000);
        var app = Child(root, Memory);
        Assert.True(service.TryCharge(1000, 0));
        Assert.True(app.TryCharge(Memory - 1000, 0));
        // The service keeps its guarantee, so the app would take 1000 that there are not.
        Assert.False(app.TryCharge(1000, 0, service));
    }

    // However programs start, end, take, give back and hand on: what is committed is what it adds up to, and never more than there is.
    [Fact]
    public void WhatIsCommittedAlwaysAddsUp()
    {
        var random = new Random(257);
        var root = Quota.CreateRoot(Memory, 1000, new CapabilityTable(4, 4096), new SchedGroup("root", 100_000));
        var live = new List<(Quota Quota, List<ulong> Charges)> { (root, []) };
        var all = new List<(Quota Quota, List<ulong> Charges)>(live);
        for (var step = 0; step < 20_000; step++)
        {
            var (quota, charges) = live[random.Next(live.Count)];
            var bytes = (ulong)random.Next(1, (int)Memory / 8);
            switch (random.Next(5))
            {
                case 0 when live.Count < 12:
                    var terms = new MemoryTerms((ulong)random.Next((int)Memory / 2, (int)Memory), (ulong)random.Next((int)Memory / 10), (ulong)random.Next((int)Memory / 10));
                    if (quota.TryCarve(terms, 1, 1, 1, new CapabilityTable(4, 4096), new SchedGroup("c", 0), out var child) == Status.Ok)
                    {
                        live.Add((child, []));
                        all.Add(live[^1]);
                    }

                    break;
                case 1 when quota != root:
                    live.RemoveAll(each => each.Quota == quota);
                    quota.Die();
                    break;
                case 2 when charges.Count > 0:
                    var (to, theirs) = live[random.Next(live.Count)];
                    if (to != quota && to.TryCharge(charges[0], 0, quota))
                    {
                        theirs.Add(charges[0]);
                        quota.Refund(charges[0], 0);
                        charges.RemoveAt(0);
                    }

                    break;
                case 3:
                    var (holder, held) = all[random.Next(all.Count)];
                    if (held.Count > 0)
                    {
                        holder.Refund(held[^1], 0);
                        held.RemoveAt(held.Count - 1);
                    }

                    break;
                default:
                    if (quota.TryCharge(bytes, 0))
                        charges.Add(bytes);
                    break;
            }

            ulong sum = 0;
            foreach (var (each, held) in all)
            {
                var used = held.Aggregate(0UL, (total, charge) => total + charge);
                Assert.Equal(used, each.MemoryUsed);
                sum += Math.Max(used, each.MemoryGuaranteed);
            }

            Assert.Equal(sum, root.MemoryCommitted);
            Assert.InRange(root.MemoryCommitted, 0UL, Memory);
        }
    }
}
