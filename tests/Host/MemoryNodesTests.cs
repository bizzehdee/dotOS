using DotKernel.Core.Mm;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>NUMA nodes (#103): what the firmware says of them, frames from a preferred one, and where an address space is at home.</summary>
public sealed unsafe class MemoryNodesTests
{
    private const ulong Page = 4096;

    [Fact]
    public void TheSratAndTheSlitGiveMemoryAndDistances()
    {
        var srat = new List<byte>(new byte[12]);
        srat.AddRange(MemoryEntry(5, 0x10_0000, 0x10_0000));
        srat.AddRange([0, 16, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);    // a CPU between them
        srat.AddRange(MemoryEntry(1, 0x40_0000, 0x20_0000));
        srat.AddRange(MemoryEntry(1, 0x80_0000, 0x20_0000, flags: 0));       // disabled
        srat.AddRange(MemoryEntry(5, 0x20_0000, 0x10_0000));
        srat.AddRange(MemoryEntry(2, 0x45_0000, 0x10_0000));                 // overlaps node 1's
        srat.AddRange(MemoryEntry(2, 0x90_0000, 0));                         // empty
        srat.AddRange(MemoryEntry(2, ~0UL - 0xFFF, 0x10_0000));              // wraps
        using var sratTable = Load(AcpiImage.Table("SRAT", [.. srat], revision: 3));
        Assert.True(Srat.TryRead(sratTable.Pointer, (uint)sratTable.Size, out var read));

        var nodes = new MemoryNodes();
        NodeTables.ReadMemory(read, ref nodes);
        nodes.AddNode(3);                                                    // CPUs without memory

        Assert.Equal(3, nodes.NodeCount);
        Assert.Equal(3, nodes.Refused);
        Assert.Equal((5u, 1u, 3u), (nodes.IdOf(0), nodes.IdOf(1), nodes.IdOf(2)));
        Assert.Equal((0, 1, 0), (nodes.NodeOf(0x100), nodes.NodeOf(0x450), nodes.NodeOf(0x2FF)));
        Assert.Equal(MemoryNodes.None, nodes.NodeOf(0x300));

        // Six localities; 3 is nearer to 1 than to 5, the others are as far from each other.
        var slit = new List<byte>([6, 0, 0, 0, 0, 0, 0, 0]);
        for (var from = 0; from < 6; from++)
        {
            for (var to = 0; to < 6; to++)
                slit.Add((byte)(from == to ? 10 : (from, to) is (3, 1) or (1, 3) ? 12 : 21));
        }

        using var slitTable = Load(AcpiImage.Table("SLIT", [.. slit]));
        Assert.True(Slit.TryRead(slitTable.Pointer, (uint)slitTable.Size, out var distances));
        NodeTables.ReadDistances(distances, ref nodes);
        nodes.Finish();

        Assert.Equal([0, 1, 2], Order(ref nodes, 0));
        Assert.Equal([1, 2, 0], Order(ref nodes, 1));
        Assert.Equal([2, 1, 0], Order(ref nodes, 2));
        Assert.False(Slit.TryRead(slitTable.Pointer, (uint)slitTable.Size - 1, out _));     // shorter than it says
    }

    [Fact]
    public void WhatIsBeyondTheLimitsIsLeftOut()
    {
        var nodes = new MemoryNodes();
        for (uint i = 0; i < 100; i++)
            nodes.AddMemory(i * 2 * Page, Page, i);

        Assert.Equal((MemoryNodes.MaxNodes, MemoryNodes.MaxNodes), (nodes.NodeCount, nodes.RangeCount));
        Assert.Equal(100 - MemoryNodes.MaxNodes, nodes.Refused);
        nodes.Finish();
        Assert.Equal(MemoryNodes.None, nodes.NodeOf(2 * 50));
    }

    // Against a model that knows only the rule: the lowest free frame of the nearest node that has one, then of none.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FramesComeFromThePreferredNodeThenTheNearest(int seed)
    {
        const int Frames = 512;
        using var physical = new NativeBuffer(Frames * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, Frames * Page, MemoryMapEntryType.Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        // Borders that are no multiple of 64, a node in two pieces, and frames 400 to 449 of none.
        var nodes = new MemoryNodes();
        nodes.AddMemory(0, 100 * Page, 0);
        nodes.AddMemory(100 * Page, 77 * Page, 1);
        nodes.AddMemory(177 * Page, 223 * Page, 2);
        nodes.AddMemory(450 * Page, 62 * Page, 0);
        nodes.SetDistance(0, 1, 30);
        nodes.SetDistance(0, 2, 15);
        nodes.Finish();
        int[][] order = [[0, 2, 1], [1, 0, 2], [2, 0, 1]];
        allocator.SetNodes(in nodes);

        var free = Enumerable.Range(0, Frames).Where(f => allocator.IsFree(PhysAddr.FromFrame((ulong)f))).ToHashSet();
        var taken = new List<int>();
        var random = new Random(seed);
        for (var step = 0; step < 20_000; step++)
        {
            // Phases that fill it up and phases that empty it.
            if (random.Next(100) < (step / 1000 % 2 == 0 ? 60 : 40))
            {
                var node = random.Next(-1, 3);
                var count = random.Next(8) == 0 ? random.Next(2, 9) : 1;
                var expected = Expected(free, node < 0 ? [] : order[node], count, ref nodes);
                PhysAddr got;
                var found = count == 1
                    ? allocator.TryAllocate(FrameOwner.Process(1), node, out got)
                    : allocator.TryAllocateContiguous((ulong)count, 1, FrameOwner.Process(1), node, out got);
                Assert.Equal(expected >= 0, found);
                if (!found)
                    continue;
                Assert.Equal(expected, (int)got.FrameNumber);
                for (var i = 0; i < count; i++)
                {
                    free.Remove(expected + i);
                    taken.Add(expected + i);
                }
            }
            else if (taken.Count != 0)
            {
                var at = random.Next(taken.Count);
                Assert.Equal(FrameFreeResult.Freed, allocator.Free(PhysAddr.FromFrame((ulong)taken[at]), FrameOwner.Process(1)));
                free.Add(taken[at]);
                taken.RemoveAt(at);
            }

            for (var node = 0; node < 3; node++)
                Assert.Equal((ulong)free.Count(f => nodes.NodeOf((ulong)f) == node), allocator.FreeOn(node));
        }
    }

    [Fact]
    public void AHomeIsWhereTheFewestAreForTheCpusThatHasRoom()
    {
        var nodes = new MemoryNodes();
        for (uint i = 0; i < 4; i++)
            nodes.AddNode(i);
        nodes.SetCounts(0, 800, 1000);
        nodes.SetCounts(1, 900, 1000);
        nodes.SetCounts(2, 100, 1000);      // under an eighth
        nodes.SetCounts(3, 1000, 1000);     // no CPUs

        Assert.Equal(1, HomeChoice.Choose(ref nodes, [0, 0, 0, 0], [4, 4, 4, 0]));      // equal: more of it free
        Assert.Equal(0, HomeChoice.Choose(ref nodes, [0, 1, 0, 0], [4, 4, 4, 0]));
        Assert.Equal(1, HomeChoice.Choose(ref nodes, [2, 3, 0, 0], [2, 4, 4, 0]));      // 1 each CPU against 3/4
        Assert.Equal(2, HomeChoice.Choose(ref nodes, [0, 0, 9, 0], [0, 0, 4, 0]));      // the only one with CPUs
        nodes.SetCounts(0, 0, 1000);
        nodes.SetCounts(1, 10, 1000);
        Assert.Equal(1, HomeChoice.Choose(ref nodes, [5, 1, 3, 0], [4, 4, 4, 0]));      // none has room: the fewest
        Assert.Equal(MemoryNodes.None, HomeChoice.Choose(ref nodes, [0, 0, 0, 0], [0, 0, 0, 0]));
    }

    private static int Expected(HashSet<int> free, int[] order, int count, ref MemoryNodes nodes)
    {
        foreach (var node in order)
        {
            for (var f = 0; f < 512; f++)
            {
                var range = Enumerable.Range(f, count);
                var fits = true;
                foreach (var g in range)
                    fits &= free.Contains(g) && nodes.NodeOf((ulong)g) == node && (g < 400) == (f < 400);
                if (fits)
                    return f;
            }
        }

        for (var f = 0; f < 512; f++)
        {
            if (Enumerable.Range(f, count).All(free.Contains))
                return f;
        }

        return -1;
    }

    private static int[] Order(ref MemoryNodes nodes, int node)
    {
        var order = new int[nodes.NodeCount];
        for (var i = 0; i < order.Length; i++)
            order[i] = nodes.Nearest(node, i);
        return order;
    }

    private static byte[] MemoryEntry(uint node, ulong address, ulong bytes, uint flags = 1) =>
        [1, 40, .. BitConverter.GetBytes(node), 0, 0, .. BitConverter.GetBytes(address), .. BitConverter.GetBytes(bytes), 0, 0, 0, 0, .. BitConverter.GetBytes(flags), .. new byte[8]];

    private static NativeBuffer Load(byte[] bytes)
    {
        var buffer = new NativeBuffer(bytes.Length);
        buffer.Write(bytes);
        return buffer;
    }
}
