using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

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
    public void FrameZeroIsNeverHandedOut()
    {
        // The bitmap needs two pages here, so it does not fit in the one-page entry at frame 0.
        using var physical = new NativeBuffer(16 * (int)Page);
        using var map = new MemoryMapBuilder()
            .Add(0, Page, Usable)
            .Add(2 * Page, 14 * Page, Usable)
            .Add(0x1000_0000, 0x0800_0000, Usable);

        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));

        Assert.Equal(2 * Page, allocator.BitmapAddress.Value);
        Assert.True(allocator.BitmapBytes > Page);
        Assert.DoesNotContain(0UL, TakeAll(ref allocator));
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
    public void FreeRefusesFrameZeroAndAMisalignedAddress()
    {
        using var physical = new NativeBuffer(16 * (int)Page);
        using var map = new MemoryMapBuilder().Add(0, 16 * Page, Usable);
        Assert.True(FrameAllocator.TryInitialise(map.Build(), physical.Address, out var allocator, out _));
        Assert.True(allocator.TryAllocate(out var frame));

        Assert.Equal(FrameFreeResult.OutOfRange, allocator.Free(new PhysAddr(0)));
        Assert.Equal(FrameFreeResult.OutOfRange, allocator.Free(new PhysAddr(frame.Value + 8)));
        Assert.Equal(FrameFreeResult.Freed, allocator.Free(frame));
        Assert.Equal(FrameFreeResult.AlreadyFree, allocator.Free(frame));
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

    private static List<ulong> TakeAll(ref FrameAllocator allocator)
    {
        var frames = new List<ulong>();
        while (allocator.TryAllocate(out var frame))
            frames.Add(frame.FrameNumber);
        Assert.Equal(frames.Count, frames.Distinct().Count());
        return frames;
    }
}
