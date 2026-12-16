using DotKernel.Core.Mm;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class FrameBitmapTests
{
    [Fact]
    public void StartsAllUsedAndAllocatesEveryFreedFrameOnceThenFails()
    {
        using var storage = Words(200);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 200);
        Assert.Equal(0UL, bitmap.FreeCount);
        Assert.False(bitmap.TryAllocate(out _));

        bitmap.MarkFree(3, 130);
        Assert.Equal(130UL, bitmap.FreeCount);

        var seen = new HashSet<ulong>();
        while (bitmap.TryAllocate(out var frame))
        {
            Assert.InRange(frame, 3UL, 132UL);
            Assert.True(seen.Add(frame), $"frame {frame} handed out twice");
        }

        Assert.Equal(130, seen.Count);
        Assert.Equal(0UL, bitmap.FreeCount);
    }

    [Fact]
    public void AFreedFrameBelowTheHintIsFoundAgain()
    {
        using var storage = Words(256);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 256);
        bitmap.MarkFree(0, 256);
        for (var i = 0; i < 200; i++)
            Assert.True(bitmap.TryAllocate(out _));

        Assert.Equal(FrameFreeResult.Freed, bitmap.Free(5));
        Assert.True(bitmap.TryAllocate(out var frame));
        Assert.Equal(5UL, frame);
    }

    [Fact]
    public void FreeingTwiceOrOutsideIsReported()
    {
        using var storage = Words(64);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 64);
        bitmap.MarkFree(0, 64);
        Assert.True(bitmap.TryAllocate(out var frame));

        Assert.Equal(FrameFreeResult.Freed, bitmap.Free(frame));
        Assert.Equal(FrameFreeResult.AlreadyFree, bitmap.Free(frame));
        Assert.Equal(FrameFreeResult.OutOfRange, bitmap.Free(64));
        Assert.Equal(64UL, bitmap.FreeCount);
    }

    [Fact]
    public void BitsPastTheLastFrameAreNeverHandedOut()
    {
        using var storage = Words(70);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 70);
        bitmap.MarkFree(0, 1000);

        Assert.Equal(70UL, bitmap.FreeCount);
        var count = 0;
        while (bitmap.TryAllocate(out var frame))
        {
            Assert.True(frame < 70);
            count++;
        }

        Assert.Equal(70, count);
    }

    [Fact]
    public void FindsAnAlignedRunAcrossAWordBoundary()
    {
        using var storage = Words(256);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 256);
        bitmap.MarkFree(60, 100);        // frames 60-159

        Assert.True(bitmap.TryAllocateContiguous(40, 16, out var first));
        Assert.Equal(64UL, first);       // the first multiple of 16 with 40 free frames after it
        for (var frame = 64UL; frame < 104; frame++)
            Assert.False(bitmap.IsFree(frame));
        Assert.Equal(60UL, bitmap.FreeCount);
    }

    [Fact]
    public void SkipsARunBrokenByAUsedFrame()
    {
        using var storage = Words(128);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 128);
        bitmap.MarkFree(0, 128);
        bitmap.MarkUsed(10, 1);

        Assert.True(bitmap.TryAllocateContiguous(16, 1, out var first));
        Assert.Equal(11UL, first);
    }

    [Fact]
    public void ARunThatDoesNotExistIsNotFound()
    {
        using var storage = Words(128);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 128);
        bitmap.MarkFree(0, 128);
        for (var frame = 0UL; frame < 128; frame += 8)
            bitmap.MarkUsed(frame, 1);

        Assert.False(bitmap.TryAllocateContiguous(8, 1, out _));
        Assert.True(bitmap.TryAllocateContiguous(7, 1, out _));
        Assert.False(bitmap.TryAllocateContiguous(129, 1, out _));
    }

    [Theory]
    [InlineData(0UL, 1UL)]
    [InlineData(4UL, 0UL)]
    [InlineData(4UL, 3UL)]
    public void RejectsAnEmptyRunOrAnAlignmentThatIsNotAPowerOfTwo(ulong count, ulong alignment)
    {
        using var storage = Words(64);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 64);
        bitmap.MarkFree(0, 64);

        Assert.False(bitmap.TryAllocateContiguous(count, alignment, out _));
        Assert.Equal(64UL, bitmap.FreeCount);
    }

    [Fact]
    public void TheFreeCountMatchesTheBitsThroughMixedOperations()
    {
        using var storage = Words(512);
        var bitmap = new FrameBitmap((ulong*)storage.Pointer, 512);
        var random = new Random(12);
        bitmap.MarkFree(0, 512);
        var held = new List<ulong>();
        for (var step = 0; step < 5000; step++)
        {
            var action = random.Next(3);
            var runLength = (ulong)random.Next(1, 9);
            if (action == 0 && bitmap.TryAllocate(out var frame))
            {
                held.Add(frame);
            }
            else if (action == 1 && bitmap.TryAllocateContiguous(runLength, 1UL << random.Next(0, 4), out var first))
            {
                for (var i = 0UL; i < runLength; i++)
                    held.Add(first + i);
            }
            else if (held.Count > 0)
            {
                var index = random.Next(held.Count);
                Assert.Equal(FrameFreeResult.Freed, bitmap.Free(held[index]));
                held.RemoveAt(index);
            }

            Assert.Equal((ulong)(512 - held.Count), bitmap.FreeCount);
            Assert.Equal(held.Count, held.Distinct().Count());
        }
    }

    private static NativeBuffer Words(ulong frames) => new((int)(FrameBitmap.WordsFor(frames) * 8));
}
