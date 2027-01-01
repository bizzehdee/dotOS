using DotOS.Abi;
using DotKernel.Core.Caps;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>The derivation tree (#34): duplicate with fewer rights, badges set once, close re-parents, revoke cascades.</summary>
public sealed class CapabilityTreeTests
{
    [Fact]
    public void DuplicatesOnlyShrinkRightsAndSetABadgeOnce()
    {
        var table = new CapabilityTable(4, 100);
        var target = new TestObject(ObjectType.Endpoint);
        Assert.Equal(Status.Ok, CapabilityTree.Grant(table, target, Rights.Send | Rights.Duplicate, 0, out var root));

        Assert.Equal(Status.Ok, CapabilityTree.Derive(table, root, Rights.Duplicate, Rights.All, 7, table, out var badged));
        Lookup(table, badged, out var rights, out var badge);
        Assert.Equal(Rights.Send | Rights.Duplicate, rights);     // never more than the parent's
        Assert.Equal(7UL, badge);

        Assert.Equal(Status.InvalidArgument, CapabilityTree.Derive(table, badged, Rights.Duplicate, Rights.All, 8, table, out _));
        Assert.Equal(Status.Ok, CapabilityTree.Derive(table, badged, Rights.Duplicate, Rights.Send, 0, table, out var narrow));
        Lookup(table, narrow, out rights, out badge);
        Assert.Equal(Rights.Send, rights);
        Assert.Equal(7UL, badge);                                    // inherited
        Assert.Equal(Status.MissingRights, CapabilityTree.Derive(table, narrow, Rights.Duplicate, Rights.All, 0, table, out _));
        Assert.Equal(4, target.References);                          // creator and three capabilities
    }

    [Fact]
    public void MemoryObjectsCannotBeDuplicated()
    {
        var table = new CapabilityTable(4, 100);
        CapabilityTree.Grant(table, new TestObject(ObjectType.MemoryObject), Rights.All, 0, out var memory);
        Assert.Equal(Status.WrongType, CapabilityTree.Derive(table, memory, Rights.Duplicate, Rights.All, 0, table, out _));
    }

    [Fact]
    public void WhatADeviceGrantMakesGoesWhenTheGrantIsRevoked()
    {
        var table = new CapabilityTable(4, 100);
        var grant = new TestObject(ObjectType.DeviceGrant);
        CapabilityTree.Grant(table, grant, Rights.All, 0, out var deviceCopy);
        CapabilityTree.Derive(table, deviceCopy, Rights.Duplicate, Rights.All, 0, table, out var driverCopy);
        var msi = new TestObject(ObjectType.IrqHandler);
        Assert.Equal(Status.Ok, CapabilityTree.GrantUnder(table, driverCopy, msi, Rights.All, out var msiHandle));
        Assert.Equal(Status.Ok, CapabilityTree.GrantUnder(table, driverCopy, new TestObject(ObjectType.MemoryObject), Rights.All, out var dma));
        Assert.Equal(Status.InvalidHandle, CapabilityTree.GrantUnder(table, 0xDEAD, new TestObject(ObjectType.IrqHandler), Rights.All, out _));

        Assert.Equal(Status.Ok, CapabilityTree.Revoke(table, deviceCopy));
        Assert.True(Valid(table, deviceCopy));
        Assert.False(Valid(table, driverCopy));
        Assert.False(Valid(table, msiHandle));
        Assert.False(Valid(table, dma));
    }

    /// <summary>Whoever closes or revokes may use the hardware again at once, whatever other CPUs remove meanwhile (#176).</summary>
    [Fact]
    public void NothingIsLeftOfAnObjectWhenItsLastCapabilityIsGone()
    {
        var late = 0;
        var threads = Enumerable.Range(0, 4).Select(which => new Thread(() =>
        {
            var table = new CapabilityTable(4, 100);
            for (var i = 0; i < 50_000; i++)
            {
                var target = new TestObject(ObjectType.MmioRegion);
                CapabilityTree.Grant(table, target, Rights.All, 0, out var root);
                CapabilityTree.Derive(table, root, Rights.Duplicate, Rights.All, 0, table, out _);
                CapabilityTree.Revoke(table, root);
                if (target.References != 2)
                    Interlocked.Increment(ref late);
                CapabilityTree.Close(table, root);
                if (target.References != 1)
                    Interlocked.Increment(ref late);
            }
        })).ToArray();
        foreach (var thread in threads)
            thread.Start();
        foreach (var thread in threads)
            thread.Join();
        Assert.Equal(0, late);
    }

    [Fact]
    public void RevokeRemovesTheSubtreeInEveryTableAndKeepsTheRest()
    {
        var a = new CapabilityTable(4, 100);
        var b = new CapabilityTable(4, 100);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(a, target, Rights.All, 0, out var root);
        CapabilityTree.Derive(a, root, Rights.Duplicate, Rights.All, 0, a, out var child);
        CapabilityTree.Derive(a, child, Rights.Duplicate, Rights.All, 0, b, out var grandchild);   // in another table
        CapabilityTree.Derive(a, root, Rights.Duplicate, Rights.All, 0, b, out var sibling);
        CapabilityTree.Grant(b, target, Rights.All, 0, out var unrelated);

        Assert.Equal(Status.Ok, CapabilityTree.Revoke(a, child));
        Assert.True(Valid(a, child));
        Assert.False(Valid(b, grandchild));
        Assert.True(Valid(b, sibling));

        Assert.Equal(Status.Ok, CapabilityTree.Revoke(a, root));
        Assert.True(Valid(a, root));
        Assert.False(Valid(a, child));
        Assert.False(Valid(b, sibling));
        Assert.True(Valid(b, unrelated));
        Assert.Equal(1u, a.Count);
        Assert.Equal(1u, b.Count);
        Assert.Equal(3, target.References);      // creator, root, unrelated
    }

    [Fact]
    public void CloseMovesChildrenUpSoARevokeStillReachesThem()
    {
        var table = new CapabilityTable(4, 100);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(table, target, Rights.All, 0, out var root);
        CapabilityTree.Derive(table, root, Rights.Duplicate, Rights.All, 0, table, out var middle);
        CapabilityTree.Derive(table, middle, Rights.Duplicate, Rights.All, 0, table, out var leaf);

        Assert.Equal(Status.Ok, CapabilityTree.Close(table, middle));
        Assert.False(Valid(table, middle));
        Assert.True(Valid(table, leaf));
        Assert.Equal(Status.InvalidHandle, CapabilityTree.Close(table, middle));

        CapabilityTree.Revoke(table, root);
        Assert.False(Valid(table, leaf));
        Assert.True(Valid(table, root));
    }

    [Fact]
    public void ClosingARootLeavesItsChildrenAsRoots()
    {
        var table = new CapabilityTable(4, 100);
        CapabilityTree.Grant(table, new TestObject(ObjectType.Endpoint), Rights.All, 0, out var root);
        CapabilityTree.Derive(table, root, Rights.Duplicate, Rights.All, 0, table, out var child);
        CapabilityTree.Close(table, root);
        Assert.True(Valid(table, child));
        Assert.Equal(Status.Ok, CapabilityTree.Revoke(table, child));
    }

    [Fact]
    public void RevokesAChainTenThousandDeepWithoutRecursion()
    {
        var table = new CapabilityTable(16, 20_000);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(table, target, Rights.All, 0, out var root);
        var handle = root;
        for (var i = 0; i < 10_000; i++)
            Assert.Equal(Status.Ok, CapabilityTree.Derive(table, handle, Rights.Duplicate, Rights.All, 0, table, out handle));

        Assert.Equal(Status.Ok, CapabilityTree.Revoke(table, root));
        Assert.Equal(1u, table.Count);
        Assert.Equal(2, target.References);
    }

    [Fact]
    public void RevokeNeedsTheRight()
    {
        var table = new CapabilityTable(4, 100);
        CapabilityTree.Grant(table, new TestObject(ObjectType.Endpoint), Rights.Duplicate, 0, out var root);
        Assert.Equal(Status.MissingRights, CapabilityTree.Revoke(table, root));
    }

    [Fact]
    public void CloseAllGivesBackEveryReference()
    {
        var table = new CapabilityTable(4, 100);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(table, target, Rights.All, 0, out var root);
        for (var i = 0; i < 20; i++)
            CapabilityTree.Derive(table, root, Rights.Duplicate, Rights.All, 0, table, out _);
        CapabilityTree.CloseAll(table);
        Assert.Equal(0u, table.Count);
        Assert.Equal(1, target.References);
    }

    [Fact]
    public void NothingArrivesInATableAfterCloseAll()
    {
        var table = new CapabilityTable(4, 100);
        var other = new CapabilityTable(4, 100);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(other, target, Rights.All, 0, out var root);
        CapabilityTree.CloseAll(table);
        Assert.Equal(Status.QuotaExceeded, CapabilityTree.Grant(table, target, Rights.All, 0, out _));
        Assert.Equal(Status.QuotaExceeded, CapabilityTree.Derive(other, root, Rights.Duplicate, Rights.All, 0, table, out _));
        Assert.Equal(0u, table.Count);
        Assert.Equal(2, target.References);
    }

    [Fact]
    public void MoveKeepsThePlaceInTheTree()
    {
        var a = new CapabilityTable(4, 100);
        var b = new CapabilityTable(4, 100);
        CapabilityTree.Grant(a, new TestObject(ObjectType.Endpoint), Rights.All, 0, out var root);
        CapabilityTree.Derive(a, root, Rights.Duplicate, Rights.All, 0, a, out var child);
        Assert.Equal(Status.Ok, CapabilityTree.Move(a, child, Rights.Transfer, b, out var moved));
        Assert.False(Valid(a, child));
        Assert.True(Valid(b, moved));
        CapabilityTree.Revoke(a, root);
        Assert.False(Valid(b, moved));
    }

    /// <summary>#254: it was put back under another handle, which nobody was told.</summary>
    [Fact]
    public void AMoveWithoutRoomLeavesTheCapabilityAsItWas()
    {
        var a = new CapabilityTable(4, 2);
        var b = new CapabilityTable(4, 1);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(a, target, Rights.All, 0, out var root);
        CapabilityTree.Derive(a, root, Rights.Duplicate, Rights.All, 0, a, out var child);
        CapabilityTree.Grant(b, new TestObject(ObjectType.Endpoint), Rights.All, 0, out var other);
        Assert.Equal(Status.QuotaExceeded, CapabilityTree.Move(a, child, Rights.Transfer, b, out var moved));
        Assert.Equal(0ul, moved);
        Assert.Null(target.LastMoved);
        Assert.True(Valid(a, child));
        Assert.Equal((2u, 1u), (a.Count, b.Count));

        CapabilityTree.Close(b, other);
        Assert.Equal(Status.Ok, CapabilityTree.Move(a, child, Rights.Transfer, b, out moved));
        Assert.True(Valid(b, moved));
        Assert.Equal((1u, 1u), (a.Count, b.Count));
        CapabilityTree.Revoke(a, root);
        Assert.False(Valid(b, moved));
    }

    [Fact]
    public void AMoveWithinAFullTableGivesAnotherHandle()
    {
        var a = new CapabilityTable(4, 1);
        CapabilityTree.Grant(a, new TestObject(ObjectType.Endpoint), Rights.All, 0, out var root);
        Assert.Equal(Status.Ok, CapabilityTree.Move(a, root, Rights.Transfer, a, out var moved));
        Assert.False(Valid(a, root));
        Assert.True(Valid(a, moved));
        Assert.Equal((1u, 1u), (a.Count, a.Peak));
    }

    [Fact]
    public void EveryCapabilityMadeAndRemovedIsReportedWithItsRights()
    {
        var a = new CapabilityTable(8, 100);
        var b = new CapabilityTable(8, 100);
        var target = new TestObject(ObjectType.Endpoint);
        CapabilityTree.Grant(a, target, Rights.All, 0, out var root);
        CapabilityTree.Derive(a, root, Rights.Duplicate, Rights.Send | Rights.Duplicate | Rights.Transfer, 0, a, out var sender);
        CapabilityTree.Derive(a, root, Rights.Duplicate, Rights.Receive | Rights.Transfer, 0, b, out var receiver);
        CapabilityTree.Derive(a, sender, Rights.Duplicate, Rights.Send, 0, b, out var grandchild);
        Assert.Equal(4, target.Added);
        Assert.Equal(2, target.ReceiveCapabilities);                 // the root and `receiver`

        Assert.Equal(Status.Ok, CapabilityTree.Locate(b, receiver, out var record));
        Assert.Equal(Status.Ok, CapabilityTree.Move(b, receiver, Rights.Transfer, a, out var moved));
        Assert.Equal(4, target.Added);                               // a move is neither, but is reported with its record
        Assert.Equal(0, target.Removed);
        Assert.Same(record, target.LastMoved);
        Assert.Equal(Status.Ok, CapabilityTree.Locate(a, moved, out var after));
        Assert.Same(record, after);
        Assert.Equal(Status.InvalidHandle, CapabilityTree.Locate(b, receiver, out _));

        CapabilityTree.Close(a, moved);
        Assert.Equal(1, target.Removed);
        Assert.Equal(1, target.ReceiveCapabilities);

        CapabilityTree.Revoke(a, root);                              // `sender` and `grandchild`
        Assert.Equal(3, target.Removed);
        Assert.Equal(1, target.ReceiveCapabilities);
        Assert.False(Valid(b, grandchild));

        CapabilityTree.CloseAll(a);
        Assert.Equal(4, target.Removed);
        Assert.Equal(0, target.ReceiveCapabilities);
        Assert.Equal(1, target.References);                          // the creator's
    }

    private static bool Valid(CapabilityTable table, ulong handle)
    {
        var status = table.Lookup(handle, ObjectType.None, Rights.None, out var target, out _, out _);
        target?.Release();
        return status == Status.Ok;
    }

    private static void Lookup(CapabilityTable table, ulong handle, out Rights rights, out ulong badge)
    {
        Assert.Equal(Status.Ok, table.Lookup(handle, ObjectType.None, Rights.None, out var target, out rights, out badge));
        target.Release();
    }

    private sealed class TestObject(ObjectType type) : KernelObject
    {
        public override ObjectType Type => type;

        public int Added { get; private set; }

        public int Removed { get; private set; }

        public int ReceiveCapabilities { get; private set; }

        public Capability? LastMoved { get; private set; }

        public override void CapabilityAdded(Rights rights)
        {
            Added++;
            if ((rights & Rights.Receive) != 0)
                ReceiveCapabilities++;
        }

        public override void CapabilityRemoved(Capability capability)
        {
            Removed++;
            if ((capability.Rights & Rights.Receive) != 0)
                ReceiveCapabilities--;
        }

        public override void CapabilityMoved(Capability capability) => LastMoved = capability;
    }
}
