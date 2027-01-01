using DotOS.Abi;
using DotKernel.Core.Caps;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>A process's capability table (#33): handles, lookups by type and rights, stale handles, growth and the limit.</summary>
public sealed class CapabilityTableTests
{
    private const int IndexBits = CapabilityTable.IndexBits;

    [Fact]
    public void HandlesAreGenerationAndIndexAndNeverZero()
    {
        var table = new CapabilityTable(4, 100);
        Assert.Equal(Status.Ok, table.Insert(Cap(ObjectType.Endpoint), out var first));
        Assert.Equal(Status.Ok, table.Insert(Cap(ObjectType.Endpoint), out var second));
        Assert.NotEqual(0UL, first);
        Assert.Equal(1UL, first & ((1UL << IndexBits) - 1));
        Assert.Equal(2UL, second & ((1UL << IndexBits) - 1));
        Assert.Equal(2u, table.Count);
    }

    [Fact]
    public void LookupChecksTypeAndRightsAndTakesAReference()
    {
        var table = new CapabilityTable(4, 100);
        var target = new TestObject(ObjectType.Notification);
        table.Insert(new Capability(target, Rights.Signal | Rights.Duplicate, 42), out var handle);

        Assert.Equal(Status.Ok, table.Lookup(handle, ObjectType.Notification, Rights.Signal, out var found, out var rights, out var badge));
        Assert.Same(target, found);
        Assert.Equal(Rights.Signal | Rights.Duplicate, rights);
        Assert.Equal(42UL, badge);
        Assert.Equal(2, target.References);     // the creator's and the lookup's
        Assert.Equal(Status.Ok, table.Lookup(handle, ObjectType.None, Rights.None, out _, out _, out _));

        Assert.Equal(Status.WrongType, table.Lookup(handle, ObjectType.Endpoint, Rights.None, out var none, out _, out _));
        Assert.Null(none);
        Assert.Equal(Status.MissingRights, table.Lookup(handle, ObjectType.Notification, Rights.Wait, out _, out _, out _));
        Assert.Equal(3, target.References);     // refused lookups take none
    }

    [Fact]
    public void AStaleHandleStaysInvalidAfterItsSlotIsReused()
    {
        var table = new CapabilityTable(2, 100);
        var old = new Capability(new TestObject(ObjectType.Endpoint), Rights.Send, 0);
        table.Insert(old, out var oldHandle);
        table.Remove(old);
        Assert.Equal(Status.InvalidHandle, table.Lookup(oldHandle, ObjectType.None, Rights.None, out _, out _, out _));

        table.Insert(Cap(ObjectType.Endpoint), out var newHandle);
        Assert.Equal(oldHandle & ((1UL << IndexBits) - 1), newHandle & ((1UL << IndexBits) - 1));    // the same slot
        Assert.NotEqual(oldHandle, newHandle);
        Assert.Equal(Status.InvalidHandle, table.Lookup(oldHandle, ObjectType.None, Rights.None, out _, out _, out _));
        Assert.Equal(Status.Ok, table.Lookup(newHandle, ObjectType.None, Rights.None, out _, out _, out _));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData((1UL << IndexBits) - 1)]
    [InlineData(5UL)]
    [InlineData(0xFFFF_FFFF_FFFF_FFFFUL)]
    public void HandlesThatNameNoSlotAreInvalid(ulong handle)
    {
        var table = new CapabilityTable(4, 100);
        table.Insert(Cap(ObjectType.Endpoint), out _);
        Assert.Equal(Status.InvalidHandle, table.Lookup(handle, ObjectType.None, Rights.None, out _, out _, out _));
    }

    [Fact]
    public void ASlotSetAsideIsNobodyElses()
    {
        var table = new CapabilityTable(2, 1);
        Assert.True(table.TryReserve(isWithin: false));
        Assert.False(table.TryReserve(isWithin: false));
        Assert.Equal(Status.QuotaExceeded, CapabilityTree.Grant(table, new TestObject(ObjectType.Endpoint), Rights.All, 0, out _));
        Assert.Equal(1u, table.Count);
    }

    [Fact]
    public void GrowsUpToItsLimitThenRefuses()
    {
        var table = new CapabilityTable(2, 50);
        var handles = new HashSet<ulong>();
        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(Status.Ok, table.Insert(Cap(ObjectType.Endpoint), out var handle));
            Assert.True(handles.Add(handle));
        }

        Assert.Equal(Status.QuotaExceeded, table.Insert(Cap(ObjectType.Endpoint), out _));
        foreach (var handle in handles)
            Assert.Equal(Status.Ok, table.Lookup(handle, ObjectType.Endpoint, Rights.None, out _, out _, out _));
        Assert.False(table.TrySetLimit(49));
        Assert.True(table.TrySetLimit(60));
        Assert.Equal(Status.Ok, table.Insert(Cap(ObjectType.Endpoint), out _));
    }

    /// <summary>Growth runs under spinlocks, where freeing a large array could wait for ever (#158): a close, which holds none, does it.</summary>
    [Fact]
    public void TheArraysItOutgrewAreFreedByTheNextClose()
    {
        var table = new CapabilityTable(4, 100);
        ulong handle = 0;
        while (!table.HasOutgrown)
            Assert.Equal(Status.Ok, CapabilityTree.Grant(table, new TestObject(ObjectType.Endpoint), Rights.Send, 0, out handle));
        Assert.Equal(Status.Ok, CapabilityTree.Grant(table, new TestObject(ObjectType.Endpoint), Rights.Send, 0, out _));
        Assert.True(table.HasOutgrown);
        Assert.Equal(Status.Ok, CapabilityTree.Close(table, handle));
        Assert.False(table.HasOutgrown);
    }

    [Fact]
    public void FreedSlotsAreReusedBeforeTheTableGrows()
    {
        var table = new CapabilityTable(4, 100);
        var caps = new Capability[3];
        for (var i = 0; i < 3; i++)
        {
            caps[i] = Cap(ObjectType.Endpoint);
            table.Insert(caps[i], out _);
        }

        var capacity = table.Capacity;
        table.Remove(caps[1]);
        Assert.Null(caps[1].Table);
        Assert.Equal(0u, caps[1].Index);
        table.Insert(Cap(ObjectType.Endpoint), out var reused);
        Assert.Equal(2UL, reused & ((1UL << IndexBits) - 1));
        Assert.Equal(capacity, table.Capacity);
    }

    [Fact]
    public void TheLastReleaseReachesTheObject()
    {
        var target = new TestObject(ObjectType.Endpoint);
        target.AddReference();
        target.Release();
        Assert.False(target.Gone);
        target.Release();
        Assert.True(target.Gone);
    }

    [Fact]
    public void ASharedReferenceIsReleasedAndTheLastOneIsLeft()
    {
        var target = new TestObject(ObjectType.Thread);
        target.AddReference();
        Assert.True(target.TryReleaseShared());
        Assert.False(target.TryReleaseShared());
        Assert.Equal(1, target.References);
        Assert.False(target.Gone);
        target.Release();
        Assert.True(target.Gone);
    }

    private static Capability Cap(ObjectType type) => new(new TestObject(type), Rights.All, 0);

    private sealed class TestObject(ObjectType type) : KernelObject
    {
        public override ObjectType Type => type;

        public bool Gone { get; private set; }

        protected override void Unreferenced() => Gone = true;
    }
}
