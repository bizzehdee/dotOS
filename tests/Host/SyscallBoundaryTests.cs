using DotOS.Abi;
using DotKernel.Core.Mm;
using DotKernel.Core.Syscalls;
using DotKernel.Hal.Contracts;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// The pure parts of the syscall boundary (#28): the branch-free number clamp, and the checked copies between the
/// kernel and user memory over a fake page walk.
/// </summary>
public sealed unsafe class SyscallBoundaryTests : IDisposable
{
    private const ulong Count = (ulong)SyscallNumber.Count;
    private const ulong Limit = 1UL << 47;
    private const ulong Page = 4096;
    private const ulong Base = 0x0060_0000;

    private readonly NativeBuffer _frames = new(4 * (int)Page);

    private readonly List<(ulong From, ulong Bytes)> _codeWritten = [];

    public void Dispose() => _frames.Dispose();

    [Theory]
    [InlineData(0UL, 0UL)]
    [InlineData(1UL, 1UL)]
    [InlineData(Count - 1, Count - 1)]
    [InlineData(Count, 0UL)]
    [InlineData(Count + 1, 0UL)]
    [InlineData(0x7FFF_FFFF_FFFF_FFFFUL, 0UL)]
    [InlineData(0x8000_0000_0000_0000UL, 0UL)]
    [InlineData(0x8000_0000_0000_0001UL, 0UL)]
    [InlineData(ulong.MaxValue, 0UL)]
    public void ClampKeepsNumbersBelowTheCountAndZeroesTheRest(ulong number, ulong expected) =>
        Assert.Equal(expected, SyscallTable.Clamp(number, Count));

    [Fact]
    public void ClampAgreesWithAComparisonOverManyNumbers()
    {
        var random = new Random(28);
        for (var i = 0; i < 100_000; i++)
        {
            var number = (ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63);
            var count = (ulong)random.Next(1, 1 << 20);
            Assert.Equal(number < count ? number : 0, SyscallTable.Clamp(number, count));
        }
    }

    [Fact]
    public void CopiesInAcrossPageBoundaries()
    {
        var pages = Pages(PageFlags.Read | PageFlags.User, PageFlags.Read | PageFlags.User);
        Fill(0, 2 * Page);
        var destination = new byte[300];
        fixed (byte* to = destination)
            Assert.Equal(Status.Ok, UserCopy.In(ref pages, Base + Page - 100, to, 300, Limit));
        for (var i = 0; i < 300; i++)
            Assert.Equal((byte)(Page - 100 + (ulong)i), destination[i]);
    }

    [Fact]
    public void CopiesOutOnlyToWritablePages()
    {
        var pages = Pages(PageFlags.Read | PageFlags.Write | PageFlags.User, PageFlags.Read | PageFlags.User);
        var source = new byte[200];
        Array.Fill(source, (byte)0xAB);
        fixed (byte* from = source)
        {
            Assert.Equal(Status.Ok, UserCopy.Out(ref pages, from, Base + 10, 200, Limit));
            Assert.Equal(Status.InvalidAddress, UserCopy.Out(ref pages, from, Base + Page + 10, 200, Limit));
        }

        Assert.Equal(0xAB, _frames.Pointer[10]);
        Assert.Equal(0, _frames.Pointer[Page + 10]);
    }

    [Theory]
    [InlineData(0UL, 8UL)]                         // null
    [InlineData(0xFFFF_FFFF_8000_0000UL, 8UL)]     // the kernel
    [InlineData(Base + 3 * Page, 8UL)]             // unmapped
    [InlineData(Base + 2 * Page - 4, 8UL)]         // runs into the unmapped page
    [InlineData(Limit - 4, 8UL)]                   // past the user half
    [InlineData(Base, ulong.MaxValue)]             // would wrap
    public void RefusesAnyRangeNotEntirelyInReadableUserPages(ulong user, ulong length)
    {
        var pages = Pages(PageFlags.Read | PageFlags.User, PageFlags.Read | PageFlags.User);
        var destination = new byte[16];
        fixed (byte* to = destination)
            Assert.Equal(Status.InvalidAddress, UserCopy.In(ref pages, user, to, length, Limit));
    }

    [Fact]
    public void RefusesKernelPagesInTheUserHalf()
    {
        // A page without the User flag: never reachable through a syscall, whatever its address.
        var pages = Pages(PageFlags.Read, PageFlags.Read | PageFlags.User);
        var destination = new byte[8];
        fixed (byte* to = destination)
            Assert.Equal(Status.InvalidAddress, UserCopy.In(ref pages, Base, to, 8, Limit));
    }

    [Fact]
    public void AnEmptyCopyNeedsOnlyAValidStart()
    {
        var pages = Pages(PageFlags.Read | PageFlags.User, PageFlags.Read | PageFlags.User);
        Assert.Equal(Status.Ok, UserCopy.In(ref pages, Base + 3 * Page, null, 0, Limit));
        Assert.Equal(Status.InvalidAddress, UserCopy.In(ref pages, 0, null, 0, Limit));
    }

    [Theory]
    [InlineData(1UL, 11)]       // bytes, then words, then bytes
    [InlineData(4UL, 4)]
    [InlineData(Page - 6, 13)]  // over the page boundary
    public void ADebuggerWritesCodeAndConstantsAndIsToldWhichWasCode(ulong at, int length)
    {
        var pages = Pages(PageFlags.Read | PageFlags.Execute | PageFlags.User, PageFlags.Read | PageFlags.User);
        var source = new byte[length];
        for (var i = 0; i < length; i++)
            source[i] = (byte)(i + 1);
        var codeChanged = false;
        fixed (byte* from = source)
            Assert.Equal(Status.Ok, UserCopy.Patch(ref pages, from, Base + at, (ulong)length, Limit, ref codeChanged));

        for (var i = 0; i < length; i++)
            Assert.Equal(source[i], _frames.Pointer[at + (ulong)i]);
        Assert.Equal(0, _frames.Pointer[at - 1]);
        Assert.Equal(0, _frames.Pointer[at + (ulong)length]);
        Assert.True(codeChanged);
        Assert.Equal([(at, Math.Min((ulong)length, Page - at))], _codeWritten);
    }

    [Fact]
    public void ADebuggersWriteToDataIsNoChangeOfCode()
    {
        var pages = Pages(PageFlags.Read | PageFlags.Write | PageFlags.User, PageFlags.Read | PageFlags.User);
        var codeChanged = false;
        var value = 7UL;
        Assert.Equal(Status.Ok, UserCopy.Patch(ref pages, (byte*)&value, Base, 8, Limit, ref codeChanged));
        Assert.Equal(Status.Ok, UserCopy.Patch(ref pages, (byte*)&value, Base + Page, 8, Limit, ref codeChanged));
        Assert.False(codeChanged);
        Assert.Empty(_codeWritten);
    }

    [Theory]
    [InlineData(0UL, 8UL)]                         // null
    [InlineData(0xFFFF_FFFF_8000_0000UL, 8UL)]     // the kernel
    [InlineData(Base + 2 * Page, 8UL)]             // unmapped
    [InlineData(Limit - 4, 8UL)]                   // past the user half
    [InlineData(Base, ulong.MaxValue)]             // would wrap
    [InlineData(Base, 8UL)]                        // not a user page
    public void ADebuggerWritesOnlyToPagesOfTheProcess(ulong user, ulong length)
    {
        var pages = Pages(PageFlags.Read | PageFlags.Write, PageFlags.Read | PageFlags.Execute | PageFlags.User);
        var codeChanged = false;
        var value = ulong.MaxValue;
        Assert.Equal(Status.InvalidAddress, UserCopy.Patch(ref pages, (byte*)&value, user, length, Limit, ref codeChanged));
        Assert.False(codeChanged);
        Assert.Equal(0, _frames.Pointer[0]);
    }

    [Fact]
    public void CodeWrittenBeforeABadPageIsStillToldOf()
    {
        var pages = Pages(PageFlags.Read | PageFlags.User, PageFlags.Read | PageFlags.Execute | PageFlags.User);
        var codeChanged = false;
        var value = ulong.MaxValue;
        Assert.Equal(Status.InvalidAddress, UserCopy.Patch(ref pages, (byte*)&value, Base + 2 * Page - 4, 8, Limit, ref codeChanged));
        Assert.True(codeChanged);
        Assert.Equal([(2 * Page - 4, 4UL)], _codeWritten);
    }

    private FakePages Pages(PageFlags first, PageFlags second) => new(_frames.Address, first, second, _codeWritten);

    private void Fill(ulong from, ulong bytes)
    {
        for (var i = from; i < from + bytes; i++)
            _frames.Pointer[i] = (byte)i;
    }

    // Two pages at Base and Base + 4096, mapped to the buffer's first two frames with the given flags.
    private readonly struct FakePages(ulong buffer, PageFlags first, PageFlags second, List<(ulong From, ulong Bytes)> written) : IUserPages
    {
        public bool Translate(ulong address, out ulong physical, out PageFlags flags)
        {
            var page = (address - Base) / Page;
            physical = page * Page + (address & (Page - 1));
            flags = page == 0 ? first : page == 1 ? second : PageFlags.None;
            return address >= Base && page < 2;
        }

        public byte* Reach(ulong physical) => (byte*)buffer + physical;

        public void CodeWritten(byte* at, ulong bytes) => written.Add(((ulong)at - buffer, bytes));
    }
}
