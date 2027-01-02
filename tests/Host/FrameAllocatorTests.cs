using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// Memory maps laid out as Limine gives them, over a buffer that stands in for the low physical memory
/// where the bitmap is placed (the "direct map" offset is the buffer's address). Entries above the
/// buffer are fine: allocation never touches the frames themselves.
/// </summary>
public sealed unsafe class FrameAllocatorTests
{
    private const ulong Page = 4096;
    private const MemoryMapEntryType Usable = MemoryMapEntryType.Usable;
    private const MemoryMapEntryType Reserved = MemoryMapEntryType.Reserved;
    private const MemoryMapEntryType Reclaimable = MemoryMapEntryType.BootloaderReclaimable;

    [Fact]
    public void PlacesTheBitmapInTheFirstFittingUsableEntryAndHandsOutOnlyUsableFrames()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(0, Page, Reserved)
            .Add(Page, 7 * Page, Usable)
            .Add(8 * Page, 8 * Page, Reserved)
            .Add(16 * Page, 4 * Page, Reclaimable)
            .Add(32 * Page, 32 * Page, Usable);

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(Page, allocator.BitmapAddress.Value);
        Assert.False(allocator.IsFree(new PhysAddr(Page)));
        Assert.Equal(64UL, allocator.FrameCount);
        Assert.Equal(6UL + 32, allocator.ManagedFrames);
        Assert.Equal(4UL, allocator.ReclaimablePendingFrames);

        var frames = TakeAll(ref allocator);
        Assert.Equal(38, frames.Count);
        Assert.All(frames, frame => Assert.True(frame is >= 2 and < 8 || frame is >= 32 and < 64, $"frame {frame} is not usable"));
    }

    [Fact]
    public void ReassignHandsAFrameToAnotherOwnerOnlyFromItsHolder()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, 64 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.True(allocator.TryAllocate(FrameOwner.Process(7), out var frame));
        Assert.False(allocator.Reassign(frame, FrameOwner.Process(8), FrameOwner.Process(9)));    // not its holder
        Assert.False(allocator.Reassign(frame, FrameOwner.Process(7), FrameOwner.Free));          // not a way to free
        Assert.True(allocator.Reassign(frame, FrameOwner.Process(7), FrameOwner.Process(8)));
        Assert.True(allocator.OwnerOf(frame).Is(FrameOwner.Process(8)));
        Assert.Equal(FrameFreeResult.NotOwner, allocator.Free(frame, FrameOwner.Process(7)));
        Assert.Equal(FrameFreeResult.Freed, allocator.Free(frame, FrameOwner.Process(8)));
        Assert.False(allocator.Reassign(frame, FrameOwner.Process(8), FrameOwner.Process(7)));    // free now
    }

    [Fact]
    public void OnlyAFrameThatAProcessHoldsCountsAsItsMemory()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, 4 * Page, Reserved).Add(4 * Page, 60 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));
        Assert.True(allocator.TryAllocate(FrameOwner.Process(7), out var held));
        Assert.True(allocator.TryAllocate(FrameOwner.Kernel, out var kernel));

        Assert.True(allocator.IsProcessMemory(held));
        Assert.False(allocator.IsProcessMemory(kernel));
        Assert.False(allocator.IsProcessMemory(new PhysAddr(2 * Page)));
        Assert.False(allocator.IsProcessMemory(new PhysAddr(64 * Page)));                 // just past the end of RAM
        Assert.False(allocator.IsProcessMemory(new PhysAddr(0x0000_FFFF_FFFF_F000)));     // registers far above it
        Assert.Equal(FrameFreeResult.Freed, allocator.Free(held, FrameOwner.Process(7)));
        Assert.False(allocator.IsProcessMemory(held));
    }

    [Fact]
    public void FrameZeroIsNeverHandedOut()
    {
        // 2048 frames need a 256-byte bitmap and an 8 KiB owner table: more than the one-page entry at
        // frame 0 holds, so they go in the second entry, inside the buffer. The third entry has no memory
        // behind it here, which is fine: allocation never touches a frame's contents.
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(0, Page, Usable)
            .Add(2 * Page, 60 * Page, Usable)
            .Add(0x40_0000, 0x40_0000, Usable);

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(2 * Page, allocator.BitmapAddress.Value);
        Assert.True(allocator.BitmapBytes + allocator.OwnerTableBytes > Page);
        Assert.DoesNotContain(0UL, TakeAll(ref allocator));
    }

    /// <summary>#260. The low part is what QEMU's firmware gives.</summary>
    [Fact]
    public void SmallGapsInTheFirmwaresSleepMemoryAreNotHandedOut()
    {
        const MemoryMapEntryType Nvs = MemoryMapEntryType.AcpiNvs;
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(Page, 63 * Page, Usable)
            .Add(0x80_0000, 8 * Page, Nvs)
            .Add(0x80_8000, 3 * Page, Usable)                        // a gap
            .Add(0x80_B000, Page, Nvs)
            .Add(0x80_C000, 8 * Page, Usable)                        // and another
            .Add(0x81_4000, 0xE_C000, Nvs)
            .Add(0x90_0000, 2 * Page, Usable)                        // the firmware's on one side only
            .Add(0xA0_0000, Page, Nvs)
            .Add(0xA0_1000, 17 * Page, Usable)                       // too large to go without
            .Add(0xA1_2000, Page, Nvs)
            .Add(0xA1_4000, 2 * Page, Usable)                        // between two, and touching neither
            .Add(0xA1_7000, Page, Nvs)
            .Add(0xA1_8000, 16 * Page, Usable)                       // the largest gap
            .Add(0xA2_8000, Page, Nvs);
        var response = map.Build();

        Assert.True(FrameAllocator.TryInitialise(response, physical.Address, out var allocator, out _));

        Assert.Equal([2UL, 4UL, 12UL], Enumerable.Range(0, (int)response->EntryCount).Select(i => (ulong)i).Where(i => FrameAllocator.IsFirmwareGap(response, i)));
        var high = TakeAll(ref allocator).Where(frame => frame >= 0x800).ToHashSet();
        Assert.Equal(2 + 17 + 2, high.Count);
        Assert.All(high, frame => Assert.True(frame is 0x900 or 0x901 or 0xA14 or 0xA15 || frame is >= 0xA01 and < 0xA12, $"frame {frame:x} is the firmware's"));
        Assert.Equal(FrameOwnerKind.Reserved, Owner(ref allocator, 0x810));
        Assert.Equal(0UL, allocator.EntriesSkipped);
    }

    [Fact]
    public void RefusesMisalignedWrappingAndOverlappingEntries()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(Page, 7 * Page, Usable)
            .Add(8 * Page + 0x800, 4 * Page, Usable)                // misaligned base
            .Add(16 * Page, 4 * Page + 1, Usable)                   // misaligned length
            .Add(24 * Page, 8 * Page, Usable)                        // overlaps the reserved entry below
            .Add(28 * Page, 2 * Page + 8, Reserved)
            .Add(40 * Page, 8 * Page, Usable)
            .Add(0xFFFF_FFFF_FFFF_F000, 2 * Page, Usable);           // wraps

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(4UL, allocator.EntriesSkipped);
        var frames = TakeAll(ref allocator);
        Assert.All(frames, frame => Assert.True(frame is >= 2 and < 8 || frame is >= 40 and < 48, $"frame {frame} came from a refused entry"));
        Assert.Equal(6 + 8, frames.Count);
    }

    [Fact]
    public void ReclaimableFramesAreHandedOutOnlyAfterTheOneReclaim()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(0, 4 * Page, Reclaimable)
            .Add(4 * Page, 4 * Page, Usable)
            .Add(16 * Page, 8 * Page, Reclaimable);

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));
        Assert.Equal(3UL, allocator.ManagedFrames);
        Assert.Equal(12UL, allocator.ReclaimablePendingFrames);
        Assert.All(TakeAll(ref allocator), frame => Assert.InRange(frame, 5UL, 7UL));

        allocator.ReclaimBootloaderMemory();
        Assert.Equal(0UL, allocator.ReclaimablePendingFrames);
        Assert.Equal(3UL + 11, allocator.ManagedFrames);   // frame 0 stays out
        var reclaimed = TakeAll(ref allocator);
        Assert.Equal(11, reclaimed.Count);
        Assert.DoesNotContain(0UL, reclaimed);

        allocator.ReclaimBootloaderMemory();
        Assert.Equal(0UL, allocator.FreeFrames);
        Assert.Equal(14UL, allocator.ManagedFrames);
    }

    [Fact]
    public void ReclaimableRangesBeyondTheLimitAreCountedAndKept()
    {
        using var physical = new NativeBuffer(16 * (int)Page);
        var builder = new MemoryMapBuilder().Add(Page, 15 * Page, Usable);
        for (var i = 0; i < FrameAllocator.MaxReclaimableRanges + 6; i++)
            builder.Add((ulong)(32 + 2 * i) * Page, Page, Reclaimable);
        using var map = builder;

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(6UL, allocator.ReclaimableRangesDropped);
        Assert.Equal((ulong)FrameAllocator.MaxReclaimableRanges, allocator.ReclaimablePendingFrames);
    }

    [Fact]
    public void ANullEntryPointerIsIgnored()
    {
        using var physical = new NativeBuffer(16 * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, 8 * Page, Usable).Add(8 * Page, 8 * Page, Usable);

        Assert.True(FrameAllocator.TryInitialise(map.Build(nullEntry: 1), physical.Address, out var allocator, out _));
        Assert.All(TakeAll(ref allocator), frame => Assert.InRange(frame, 1UL, 7UL));
    }

    [Fact]
    public void FreeRefusesFrameZeroAMisalignedAddressAndASecondFree()
    {
        using var physical = new NativeBuffer(16 * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, 16 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));
        Assert.True(allocator.TryAllocate(FrameOwner.Kernel, out var frame));

        Assert.Equal(FrameFreeResult.NotManaged, allocator.Free(new PhysAddr(0), FrameOwner.Kernel));
        Assert.Equal(FrameFreeResult.OutOfRange, allocator.Free(new PhysAddr(frame.Value + 8), FrameOwner.Kernel));
        Assert.Equal(FrameFreeResult.Freed, allocator.Free(frame, FrameOwner.Kernel));
        Assert.Equal(FrameFreeResult.AlreadyFree, allocator.Free(frame, FrameOwner.Kernel));
    }

    [Fact]
    public void ReportsEachWayItCannotStart()
    {
        using var physical = new NativeBuffer(16 * (int)Page);

        Assert.False(FrameAllocator.TryInitialise(null, physical.Address, out _, out var failure));
        Assert.Equal(1, (int)failure);   // NoMemoryMap

        using (var reservedOnly = new MemoryMapBuilder().Add(0, 16 * Page, Reserved))
        {
            Assert.False(FrameAllocator.TryInitialise(reservedOnly.Build(), physical.Address, out _, out failure));
            Assert.Equal(2, (int)failure);   // NoUsableMemory
        }

        // A reclaimable entry at 1 TiB makes the bitmap 32 MiB (2^28 frames); the only usable entry is one page.
        using var tooSmall = new MemoryMapBuilder().Add(Page, Page, Usable).Add(1UL << 40, Page, Reclaimable);
        Assert.False(FrameAllocator.TryInitialise(tooSmall.Build(), physical.Address, out _, out failure));
        Assert.Equal(3, (int)failure);   // NoRoomForBitmap
    }

    [Fact]
    public void EveryFrameStartsWithTheRightOwner()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(0, 8 * Page, Usable)
            .Add(8 * Page, 8 * Page, Reserved)
            .Add(16 * Page, 4 * Page, Reclaimable)
            .Add(32 * Page, 32 * Page, Usable);

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(FrameOwnerKind.Reserved, Owner(ref allocator, 0));          // frame 0
        var bitmapFrame = allocator.BitmapAddress.FrameNumber;
        Assert.True(bitmapFrame > 0);
        Assert.Equal(FrameOwnerKind.Kernel, Owner(ref allocator, bitmapFrame));  // the bitmap and owner table
        Assert.Equal(FrameOwnerKind.Free, Owner(ref allocator, 5));
        Assert.Equal(FrameOwnerKind.Reserved, Owner(ref allocator, 9));          // reserved entry
        Assert.Equal(FrameOwnerKind.Reserved, Owner(ref allocator, 17));         // reclaimable, not yet reclaimed
        Assert.Equal(FrameOwnerKind.Reserved, Owner(ref allocator, 25));         // a hole in the map
        Assert.Equal(FrameOwnerKind.Free, Owner(ref allocator, 40));

        allocator.ReclaimBootloaderMemory();
        Assert.Equal(FrameOwnerKind.Free, Owner(ref allocator, 17));
    }

    [Fact]
    public void OnlyTheOwnerMayFreeAFrameAndARefusalChangesNothing()
    {
        using var physical = new NativeBuffer(16 * (int)Page);
        using var map = new MemoryMapBuilder().Add(Page, 3 * Page, Reserved).Add(4 * Page, 12 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));
        var process = FrameOwner.Process(7);

        Assert.True(allocator.TryAllocate(process, out var frame));
        Assert.True(allocator.OwnerOf(frame).Is(process));
        var free = allocator.FreeFrames;

        Assert.Equal(FrameFreeResult.NotOwner, allocator.Free(frame, FrameOwner.Kernel));
        Assert.Equal(FrameFreeResult.NotOwner, allocator.Free(frame, FrameOwner.Process(8)));
        Assert.Equal(FrameFreeResult.NotManaged, allocator.Free(new PhysAddr(2 * Page), FrameOwner.Kernel));
        Assert.True(allocator.OwnerOf(frame).Is(process));
        Assert.Equal(free, allocator.FreeFrames);

        Assert.Equal(FrameFreeResult.Freed, allocator.Free(frame, process));
        Assert.Equal(FrameOwnerKind.Free, allocator.OwnerOf(frame).Kind);
    }

    [Fact]
    public void TheBitmapAndTheOwnerTableAgreeThroughMixedOperations()
    {
        using var physical = new NativeBuffer(256 * (int)Page);
        using var map = new MemoryMapBuilder().Add(Page, 255 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));
        var random = new Random(16);
        var held = new List<PhysAddr>();
        for (var step = 0; step < 2000; step++)
        {
            if (random.Next(2) == 0 && allocator.TryAllocate(FrameOwner.Kernel, out var frame))
                held.Add(frame);
            else if (random.Next(2) == 0 && allocator.TryAllocateContiguous(4, 4, FrameOwner.Kernel, out var run))
                held.AddRange(Enumerable.Range(0, 4).Select(i => PhysAddr.FromFrame(run.FrameNumber + (ulong)i)));
            else if (held.Count > 0)
            {
                var index = random.Next(held.Count);
                Assert.Equal(FrameFreeResult.Freed, allocator.Free(held[index], FrameOwner.Kernel));
                held.RemoveAt(index);
            }
        }

        for (var frame = 0UL; frame < allocator.FrameCount; frame++)
        {
            var address = PhysAddr.FromFrame(frame);
            Assert.Equal(allocator.IsFree(address), allocator.OwnerOf(address).Kind == FrameOwnerKind.Free);
        }
    }

    [Fact]
    public void TheOwnerTableFollowsTheBitmap()
    {
        using var physical = new NativeBuffer(64 * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, 64 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(64UL * sizeof(uint), allocator.OwnerTableBytes);
        Assert.Equal(FrameOwnerKind.Kernel, Owner(ref allocator, allocator.BitmapAddress.FrameNumber));
    }

    private static FrameOwnerKind Owner(ref FrameAllocator allocator, ulong frame) =>
        allocator.OwnerOf(PhysAddr.FromFrame(frame)).Kind;

    private static List<ulong> TakeAll(ref FrameAllocator allocator)
    {
        var frames = new List<ulong>();
        while (allocator.TryAllocate(FrameOwner.Kernel, out var frame))
            frames.Add(frame.FrameNumber);
        Assert.Equal(frames.Count, frames.Distinct().Count());
        return frames;
    }
}
