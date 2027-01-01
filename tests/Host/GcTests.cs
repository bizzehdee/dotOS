using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DotKernel.Core.Rt;
using DotOS.User.Runtime.Gc;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// The user-mode collector's pure parts (#43): GCDesc decoding of each shape ILC emits, size classes, allocation, the
/// object lookup conservative roots rely on, marking (with the mark-stack overflow path), sweeping and the return of
/// memory. Types are fake MethodTables with their GCDesc in front, laid out as GCDescEncoder.cs writes them.
/// </summary>
[Collection(nameof(GcTests))]
public sealed unsafe class GcTests : IDisposable
{
    private const uint HasComponentSize = 0x8000_0000;
    private const uint HasPointers = 0x0100_0000;

    private static readonly ConcurrentDictionary<ulong, ulong> s_pages = new();
    private static int s_freed;

    private readonly List<nint> _blocks = [];
    private readonly GcHeap* _heap;

    // A class { Node Next; long Value; }: one series of one reference at offset 8; 32 bytes.
    private readonly MethodTable* _node;

    // object[]: every element a reference, from offset 16.
    private readonly MethodTable* _objectArray;

    // Pair[] with Pair = { long; object; long }: the repeating form, one reference in each 24-byte element.
    private readonly MethodTable* _pairArray;

    // A class { object A; long B; object C; object D; }: two series; 48 bytes.
    private readonly MethodTable* _mixed;

    // long[]: no references.
    private readonly MethodTable* _longArray;

    public GcTests()
    {
        _node = Type(32, 0, HasPointers, [-24, 8, 1]);
        _objectArray = Type(24, 8, HasPointers, [-24, 16, 1]);
        _pairArray = Type(24, 24, HasPointers, [Half(1, 16), 24, -1]);
        _mixed = Type(48, 0, HasPointers, [-32, 24, -40, 8, 2]);
        _longArray = Type(24, 8, 0, []);
        _heap = (GcHeap*)NativeMemory.AllocZeroed((nuint)sizeof(GcHeap));
        _heap->Initialise(&AllocatePages, &FreePages);
    }

    public void Dispose()
    {
        foreach (var block in _blocks)
            NativeMemory.Free((void*)block);
        NativeMemory.Free(_heap);
    }

    [Fact]
    public void DecodesEveryGcDescShape()
    {
        Assert.Equal([8], Slots(Make(_node)));
        Assert.Equal([8, 24, 32], Slots(Make(_mixed)));
        Assert.Equal([16, 24, 32, 40], Slots(MakeArray(_objectArray, 4)));
        Assert.Equal([24, 48, 72], Slots(MakeArray(_pairArray, 3)));
        Assert.Empty(Slots(MakeArray(_objectArray, 0)));
        Assert.Empty(Slots(MakeArray(_longArray, 10)));
    }

    [Fact]
    public void PicksTheSmallestSizeClassThatFits()
    {
        Assert.Equal(0, SizeClasses.For(1));
        Assert.Equal(0, SizeClasses.For(16));
        Assert.Equal(1, SizeClasses.For(17));
        Assert.Equal(SizeClasses.Count - 1, SizeClasses.For(SizeClasses.MaxSmall));
        Assert.Equal(-1, SizeClasses.For(SizeClasses.MaxSmall + 1));
        for (var c = 1; c < SizeClasses.Count; c++)
        {
            Assert.True(SizeClasses.BlockBytes(c) > SizeClasses.BlockBytes(c - 1));
            Assert.Equal(0u, SizeClasses.BlockBytes(c) % 16);
            Assert.Equal(c, SizeClasses.For(SizeClasses.BlockBytes(c)));
            Assert.Equal(c, SizeClasses.For(SizeClasses.BlockBytes(c - 1) + 1));
        }
    }

    [Fact]
    public void AllocatesDistinctZeroedBlocksAndFindsObjectsFromInteriorAddresses()
    {
        var seen = new HashSet<ulong>();
        for (var i = 0; i < 10_000; i++)
        {
            var obj = Make(_node);
            Assert.True(seen.Add(obj));
            Assert.Equal(0UL, *(ulong*)(obj + 8));
            Assert.Equal(0UL, *(ulong*)(obj + 16));
            *(ulong*)(obj + 16) = 0xDEAD;
        }

        var some = seen.First();
        Assert.True(_heap->FindObject(some, out var found) && found == some);
        Assert.True(_heap->FindObject(some + 23, out found) && found == some);
        Assert.True(_heap->FindObject(some - 8, out found) && found == some);       // the header word
        Assert.False(_heap->FindObject(0x1000, out _));
        Assert.False(_heap->FindObject(ulong.MaxValue - 16, out _));

        var large = MakeArray(_longArray, 100_000);
        Assert.True(_heap->FindObject(large + 400_000, out found) && found == large);
        Assert.Equal(0UL, *(ulong*)(large + 16 + 8 * 99_999));
    }

    [Fact]
    public void KeepsWhatIsReachableAndFreesTheRestForReuse()
    {
        // a -> b -> c kept from a root; d <-> e a cycle and f alone are garbage; m keeps g and h through two series.
        var a = Make(_node);
        var b = Make(_node);
        var c = Make(_node);
        var d = Make(_node);
        var e = Make(_node);
        var f = Make(_node);
        var m = Make(_mixed);
        var g = Make(_node);
        var h = Make(_node);
        Link(a, 8, b);
        Link(b, 8, c);
        Link(d, 8, e);
        Link(e, 8, d);
        Link(m, 8, g);
        Link(m, 32, h);
        *(ulong*)(c + 16) = 77;

        Collect(a + 12, m);     // a by an interior address, as a conservative root
        foreach (var live in new[] { a, b, c, m, g, h })
            Assert.True(_heap->FindObject(live, out _));
        foreach (var dead in new[] { d, e, f })
            Assert.False(_heap->FindObject(dead, out _));
        Assert.Equal(5UL * 32 + 48, _heap->LiveBytes);

        // The freed blocks come back before fresh ones.
        var again = new HashSet<ulong> { Make(_node), Make(_node), Make(_node) };
        Assert.Equal(new HashSet<ulong> { d, e, f }, again);
        Assert.Equal(77UL, *(ulong*)(c + 16));
    }

    [Fact]
    public void FollowsArraysOfReferencesAndOfStructsHoldingReferences()
    {
        var references = MakeArray(_objectArray, 3);
        var pairs = MakeArray(_pairArray, 2);
        var x = Make(_node);
        var y = Make(_node);
        var z = Make(_node);
        var lost = Make(_node);
        Link(references, 16 + 8 * 2, x);
        Link(pairs, 16 + 8, y);              // element 0's reference
        Link(pairs, 16 + 24 + 8, z);         // element 1's reference
        *(ulong*)(pairs + 16) = lost;        // element 0's first long: not a reference
        Collect(references, pairs);
        foreach (var live in new[] { references, pairs, x, y, z })
            Assert.True(_heap->FindObject(live, out _));
        Assert.False(_heap->FindObject(lost, out _));
    }

    [Fact]
    public void AnOverflowingMarkStackStillMarksEverything()
    {
        // 12,000 references from one array overflow the 8,192-entry stack; the rescan marks the rest, and the next
        // collection starts with a stack twice the size.
        const int count = 12_000;
        var array = MakeArray(_objectArray, count);
        var nodes = new ulong[count];
        for (var i = 0; i < count; i++)
        {
            nodes[i] = Make(_node);
            Link(array, 16 + 8UL * (ulong)i, nodes[i]);
            if (i > 0)
                Link(nodes[i], 8, nodes[i - 1]);
        }

        Collect(array);
        Assert.True(_heap->Overflowed);
        Assert.All(nodes, node => Assert.True(_heap->FindObject(node, out _)));
        Collect(array);
        Assert.False(_heap->Overflowed);
        Assert.All(nodes, node => Assert.True(_heap->FindObject(node, out _)));
    }

    [Fact]
    public void GivesBackEmptySegmentsBeyondOnePerClassAndDeadLargeObjects()
    {
        var before = s_freed;
        var nodes = new List<ulong>();
        for (var i = 0; i < 30_000; i++)       // about four 256 KiB segments of 32-byte blocks
            nodes.Add(Make(_node));
        var large = MakeArray(_longArray, 50_000);
        var segments = _heap->SegmentCount;
        Assert.True(segments >= 5);
        var committed = _heap->CommittedBytes;

        Collect();
        Assert.Equal(1, _heap->SegmentCount);
        Assert.Equal(GcHeap.SegmentBytes, _heap->CommittedBytes);
        Assert.True(committed > _heap->CommittedBytes);
        Assert.Equal(before, s_freed);         // nothing returned until ReleasePending
        _heap->ReleasePending();
        Assert.Equal(before + segments - 1, s_freed);
        Assert.False(_heap->FindObject(large, out _));
        Assert.Equal(0UL, _heap->LiveBytes);
    }

    [Fact]
    public void TriggersAfterFourMegabytesOrTheLiveSize()
    {
        Assert.False(_heap->ShouldCollect);
        for (var i = 0; i < (int)(GcHeap.MinimumTrigger / 32); i++)
            Make(_node);
        Assert.True(_heap->ShouldCollect);
        Collect();
        Assert.False(_heap->ShouldCollect);
    }

    [Fact]
    public void AThreadsBlocksAreItsOwnUntilTheyGoBack()
    {
        var thread = default(ThreadBlocks);
        Assert.Equal(0UL, Take(ref thread, 1));
        thread.Made();
        var count = thread.NextFill(1);
        thread.Fill(1, _heap->TakeBlocks(1, count));
        var seen = new HashSet<ulong>();
        for (var i = 0; i < count / 2; i++)
        {
            var block = Take(ref thread, 1);
            *(MethodTable**)(block + 8) = _node;
            thread.Made();
            Assert.True(seen.Add(block));
        }

        // Nobody else gets those that it still has.
        for (var i = 0; i < 2 * count; i++)
            Assert.True(seen.Add(Make(_node) - 8));
        thread.GiveBack(_heap);
        Assert.Equal(0UL, Take(ref thread, 1));
        for (var i = 0; i < count - count / 2; i++)
            Assert.True(seen.Add(Make(_node) - 8));
        Assert.Equal(seen.Max() - seen.Min(), 32UL * (ulong)(seen.Count - 1));      // none was lost: they lie side by side
    }

    /// <summary>Stopped at each place where a collection can find it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ACollectionKeepsTheBlocksOfAThreadInTheMiddleOfAnObject(bool tookOne, bool hasType)
    {
        var thread = default(ThreadBlocks);
        ulong making = 0;
        var free = thread.NextFill(1);
        if (tookOne)
        {
            thread.Fill(1, _heap->TakeBlocks(1, free--));
            making = Take(ref thread, 1);
            if (hasType)
                *(MethodTable**)(making + 8) = _node;
        }
        else
        {
            Take(ref thread, 1);
            thread.Fill(1, _heap->TakeBlocks(1, free));
        }

        thread.Settle(_heap, isStopped: true);
        Collect();
        Assert.Equal(hasType, _heap->FindObject(making + 8, out _));

        var others = new HashSet<ulong>();
        for (var i = 0; i < 1000; i++)
            others.Add(Make(_node) - 8);
        Assert.DoesNotContain(making, others);
        if (making != 0)
        {
            Assert.All(Enumerable.Range(hasType ? 2 : 0, 2), word => Assert.Equal(0UL, ((ulong*)making)[word]));
            *(MethodTable**)(making + 8) = _node;
        }

        thread.Made();
        for (; free > 0; free--)
        {
            var block = Take(ref thread, 1);
            Assert.NotEqual(0UL, block);
            thread.Made();
            Assert.DoesNotContain(block, others);
        }

        // And once it is done they are garbage as any other.
        thread.Settle(_heap, isStopped: true);
        Collect();
        Assert.False(_heap->FindObject(making + 8, out _));
        Assert.Equal(0UL, _heap->LiveBytes);
    }

    [Fact]
    public void ACollectionTakesBackTheBlocksOfAThreadThatIsNotUsingThem()
    {
        var thread = default(ThreadBlocks);
        thread.Fill(1, _heap->TakeBlocks(1, 64));
        thread.Settle(_heap, isStopped: false);
        Collect();
        Assert.Equal(64UL * 32, _heap->LiveBytes);

        thread.Settle(_heap, isStopped: true);
        Collect();
        Assert.Equal(0UL, _heap->LiveBytes);
        Assert.Equal(0UL, Take(ref thread, 1));
    }

    [Fact]
    public void BlocksWithoutATypeAreNotTakenForObjectsWhenTheMarkStackOverflows()
    {
        var thread = default(ThreadBlocks);
        thread.Fill(1, _heap->TakeBlocks(1, 64));
        const int count = 12_000;
        var array = MakeArray(_objectArray, count);
        for (var i = 0; i < count; i++)
            Link(array, 16 + 8UL * (ulong)i, Make(_node));
        _heap->BeginCollection();
        thread.Settle(_heap, isStopped: false);
        _heap->Mark(array);
        _heap->Drain();
        _heap->Sweep();
        Assert.True(_heap->Overflowed);
        for (var i = 0; i < 64; i++)
        {
            Assert.NotEqual(0UL, Take(ref thread, 1));
            thread.Made();
        }
    }

    /// <summary>32 threads have to fit into a program with 16 MiB. What a thread uses most gets the most at once.</summary>
    [Fact]
    public void WhatAThreadHoldsIsBounded()
    {
        var thread = default(ThreadBlocks);
        int[] fills = [.. Enumerable.Range(0, 6).Select(_ => thread.NextFill(1))];
        Assert.Equal([64, 128, 256, 512, 512, 512], fills);

        var random = new Random(1);
        var held = new ulong[ThreadBlocks.Classes];
        ulong most = 0;
        for (var i = 0; i < 10_000; i++)
        {
            var c = random.Next(ThreadBlocks.Classes);
            var count = thread.NextFill(c);
            Assert.InRange(count, 2, 1024);
            held[c] = (ulong)count * SizeClasses.BlockBytes(c);
            most = Math.Max(most, held.Aggregate(0UL, (a, b) => a + b));
        }

        Assert.Equal(1024u, SizeClasses.BlockBytes(ThreadBlocks.Classes - 1));
        Assert.InRange(32 * most, 1UL, 2UL * 1024 * 1024);

        // A collection takes the lists back, and it starts small again.
        thread.Settle(_heap, isStopped: true);
        Assert.Equal(64, thread.NextFill(1));
    }

    private static ulong Take(ref ThreadBlocks thread, int sizeClass)
    {
        fixed (ThreadBlocks* blocks = &thread)
            return blocks->Take(sizeClass);
    }

    private void Collect(params ulong[] roots)
    {
        _heap->BeginCollection();
        foreach (var root in roots)
            _heap->Mark(root);
        _heap->Drain();
        _heap->Sweep();
    }

    private ulong Make(MethodTable* type)
    {
        var block = _heap->Allocate(type->BaseSize);
        Assert.NotEqual(0UL, block);
        *(MethodTable**)(block + 8) = type;
        return block + 8;
    }

    private ulong MakeArray(MethodTable* type, uint length)
    {
        var block = _heap->Allocate((type->BaseSize + (ulong)length * type->ComponentSize + 7) & ~7UL);
        Assert.NotEqual(0UL, block);
        *(MethodTable**)(block + 8) = type;
        *(uint*)(block + 16) = length;
        return block + 8;
    }

    private static void Link(ulong obj, ulong offset, ulong target) => *(ulong*)(obj + offset) = target;

    private static List<long> Slots(ulong obj)
    {
        var visitor = new Recorder { Object = obj, Offsets = [] };
        GcDesc.Scan((byte*)obj, ref visitor);
        return visitor.Offsets;
    }

    // A MethodTable with its GCDesc words before it (the last word nearest the MethodTable).
    private MethodTable* Type(uint baseSize, ushort componentSize, uint flags, long[] descriptor)
    {
        var bytes = descriptor.Length * 8 + MethodTable.HeaderSize;
        var block = (byte*)NativeMemory.AllocZeroed((nuint)bytes);
        _blocks.Add((nint)block);
        for (var i = 0; i < descriptor.Length; i++)
            ((long*)block)[i] = descriptor[i];
        var type = (MethodTable*)(block + descriptor.Length * 8);
        type->Flags = flags | ElementTypeClass | (componentSize != 0 ? HasComponentSize | componentSize : 0);
        type->BaseSize = baseSize;
        return type;
    }

    private const uint ElementTypeClass = (uint)ElementType.Class << 26;

    // Two half-words in one item word: the pointer count, then the bytes to skip.
    private static long Half(ushort pointers, ushort skip) => pointers | ((long)skip << 32);

    private static ulong AllocatePages(ulong pages)
    {
        var memory = (ulong)NativeMemory.AlignedAlloc((nuint)(pages * GcHeap.PageBytes), (nuint)GcHeap.PageBytes);
        NativeMemory.Clear((void*)memory, (nuint)(pages * GcHeap.PageBytes));
        s_pages[memory] = pages;
        return memory;
    }

    private static void FreePages(ulong address)
    {
        Assert.True(s_pages.TryRemove(address, out _));
        Interlocked.Increment(ref s_freed);
        NativeMemory.AlignedFree((void*)address);
    }

    private struct Recorder : IReferenceVisitor
    {
        public ulong Object;
        public List<long> Offsets;

        public void Visit(ulong* slot) => Offsets.Add((long)((ulong)slot - Object));
    }
}
