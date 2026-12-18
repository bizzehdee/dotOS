using System.Runtime.InteropServices;
using DotKernel.User.Runtime;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The user runtime's pure parts (#42): the page heap's address ranges and allocation table, and the argument split.</summary>
public sealed unsafe class UserRuntimeTests
{
    private const ulong Page = AddressRanges.PageBytes;
    private const ulong Low = 0x10_0000_0000;
    private const ulong High = Low + 64 * Page;

    [Fact]
    public void TakesFromTheFrontierUntilTheWindowIsFull()
    {
        using var storage = new Storage<PageRange>(4);
        var ranges = NewRanges(storage);
        Assert.Equal(Low, ranges.Take(10));
        Assert.Equal(Low + 10 * Page, ranges.Take(50));
        Assert.Equal(0UL, ranges.Take(5));
        Assert.Equal(Low + 60 * Page, ranges.Take(4));
        Assert.Equal(0UL, ranges.Take(1));
        Assert.Equal(0UL, ranges.Take(0));
    }

    [Fact]
    public void ReusesReleasedRangesFirstFitAndCoalescesThem()
    {
        using var storage = new Storage<PageRange>(4);
        var ranges = NewRanges(storage);
        var a = ranges.Take(4);
        var b = ranges.Take(4);
        var c = ranges.Take(4);
        var d = ranges.Take(4);
        Assert.True(ranges.Give(a, 4));
        Assert.True(ranges.Give(c, 4));
        Assert.Equal(2, ranges.Count);

        // First fit splits the first range that is big enough.
        Assert.Equal(a, ranges.Take(2));
        Assert.Equal(a + 2 * Page, ranges.Take(2));
        Assert.Equal(1, ranges.Count);

        // b joins c above it; then a's two halves join below.
        Assert.True(ranges.Give(b, 4));
        Assert.Equal(1, ranges.Count);
        Assert.Equal(new PageRange { Address = b, Pages = 8 }, ranges.At(0));
        Assert.True(ranges.Give(a + 2 * Page, 2));
        Assert.True(ranges.Give(a, 2));
        Assert.Equal(1, ranges.Count);
        Assert.Equal(new PageRange { Address = a, Pages = 12 }, ranges.At(0));

        // Giving back the range under the frontier lowers it, taking the free range below with it.
        Assert.True(ranges.Give(d, 4));
        Assert.Equal(0, ranges.Count);
        Assert.Equal(Low, ranges.Frontier);
    }

    [Fact]
    public void RefusesAGiveThatNeedsAnEntryWhenFullUntilTheListGrows()
    {
        using var small = new Storage<PageRange>(1);
        var ranges = NewRanges(small);
        var a = ranges.Take(1);
        ranges.Take(1);
        var c = ranges.Take(1);
        ranges.Take(1);
        Assert.True(ranges.Give(a, 1));
        Assert.True(ranges.IsFull);
        Assert.False(ranges.Give(c, 1));
        Assert.Equal(1, ranges.Count);

        using var bigger = new Storage<PageRange>(4);
        ranges.MoveStorage(bigger.Pointer, 4);
        Assert.True(ranges.Give(c, 1));
        Assert.Equal(2, ranges.Count);
        Assert.Equal(a, ranges.At(0).Address);
        Assert.Equal(c, ranges.At(1).Address);
    }

    [Fact]
    public void NeverHandsOutOverlappingRangesUnderRandomUse()
    {
        using var storage = new Storage<PageRange>(64);
        var ranges = NewRanges(storage);
        var random = new Random(42);
        var live = new List<(ulong Address, ulong Pages)>();
        for (var step = 0; step < 20_000; step++)
        {
            if (live.Count > 0 && (random.Next(2) == 0 || ranges.IsFull))
            {
                var index = random.Next(live.Count);
                Assert.True(ranges.Give(live[index].Address, live[index].Pages));
                live.RemoveAt(index);
            }
            else
            {
                var pages = (ulong)random.Next(1, 6);
                var address = ranges.Take(pages);
                if (address == 0)
                    continue;
                Assert.InRange(address, Low, High - pages * Page);
                foreach (var (other, otherPages) in live)
                    Assert.True(address + pages * Page <= other || other + otherPages * Page <= address);
                live.Add((address, pages));
            }
        }

        foreach (var (address, pages) in live)
            Assert.True(ranges.Give(address, pages));
        Assert.Equal(0, ranges.Count);
        Assert.Equal(Low, ranges.Frontier);
    }

    [Fact]
    public void FindsAllocationsByAddressAndByAnAddressInside()
    {
        using var storage = new Storage<PageAllocation>(2);
        var table = default(AllocationTable);
        table.Initialise(storage.Pointer, 2);
        Assert.True(table.Add(new PageAllocation { Address = Low + 10 * Page, Pages = 2, Handle = 7 }));
        Assert.True(table.Add(new PageAllocation { Address = Low, Pages = 4, GuardPages = 1, Handle = 9 }));
        Assert.False(table.Add(new PageAllocation { Address = Low + 20 * Page, Pages = 1 }));

        Assert.Equal(0, table.Find(Low));
        Assert.Equal(1, table.Find(Low + 10 * Page));
        Assert.Equal(-1, table.Find(Low + Page));
        Assert.Equal(0, table.FindContaining(Low + 4 * Page - 1));
        Assert.Equal(-1, table.FindContaining(Low + 4 * Page));
        Assert.Equal(1, table.FindContaining(Low + 11 * Page + 5));
        Assert.Equal(-1, table.FindContaining(Low - 1));

        using var bigger = new Storage<PageAllocation>(8);
        table.MoveStorage(bigger.Pointer, 8);
        Assert.Equal(9UL, table.RemoveAt(0).Handle);
        Assert.Equal(1, table.Count);
        Assert.Equal(7UL, table.At(0).Handle);
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("runtime", new[] { "runtime" })]
    [InlineData("runtime alpha  beta", new[] { "runtime", "alpha", "beta" })]
    [InlineData("  leading and trailing  ", new[] { "leading", "and", "trailing" })]
    [InlineData("a b c d e", new[] { "a", "b", "c", "d", "e" })]
    public void SplitsTheArgumentStringAtSpacesAfterAnEmptyProgramName(string text, string[] expected)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(text);
        var strings = new byte[bytes.Length + 2];
        var argv = new nint[CommandLine.ArgvCapacity(bytes.Length)];
        fixed (byte* input = bytes)
        fixed (byte* output = strings)
        fixed (nint* pointers = argv)
        {
            var argc = CommandLine.Split(input, bytes.Length, output, (byte**)pointers);
            Assert.Equal(expected.Length + 1, argc);
            Assert.Equal(string.Empty, Marshal.PtrToStringAnsi(argv[0]));
            for (var i = 0; i < expected.Length; i++)
                Assert.Equal(expected[i], Marshal.PtrToStringAnsi(argv[i + 1]));
            Assert.Equal(0, argv[argc]);
        }
    }

    private static AddressRanges NewRanges(Storage<PageRange> storage)
    {
        var ranges = default(AddressRanges);
        ranges.Initialise(Low, High, storage.Pointer, storage.Length);
        return ranges;
    }

    private sealed class Storage<T> : IDisposable where T : unmanaged
    {
        public Storage(int length)
        {
            Length = length;
            Pointer = (T*)NativeMemory.AllocZeroed((nuint)length, (nuint)sizeof(T));
        }

        public T* Pointer { get; }

        public int Length { get; }

        public void Dispose() => NativeMemory.Free(Pointer);
    }
}
