using DotKernel.Core.Mm;
using DotKernel.Hal.Arm64;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;
using DotKernel.Hal.RiscV64;
using DotKernel.Hal.X64;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// The pure parts of user address spaces (#29): the user range, the ASID pool, and the page-table editor's
/// handling of user roots (kernel half shared by copy, user half taken apart on destroy).
/// </summary>
[Collection(FramePoolCollection.Name)]
public sealed unsafe class UserAddressSpaceTests : IDisposable
{
    private const ulong Kernel = 0xFFFF_FFFF_8000_0000;
    private const ulong User = 0x0000_0000_0040_0000;
    private const ulong Page = 4096;
    private const ulong Large = 2 * 1024 * 1024;
    private const ulong Limit = 1UL << 47;

    private readonly FramePool _pool = new(700);
    private readonly List<(ulong Physical, ulong Bytes)> _freed = [];
    private static UserAddressSpaceTests? s_current;

    public UserAddressSpaceTests()
    {
        X64PageTableFormat.GigabytePages = true;
        s_current = this;
    }

    public static TheoryData<string> Formats => ["x64", "arm64", "sv39", "sv48"];

    public void Dispose()
    {
        s_current = null;
        _pool.Dispose();
    }

    [Theory]
    [InlineData(User, 1UL, true)]
    [InlineData(UserRange.Lowest, 1UL, true)]
    [InlineData(UserRange.Lowest - Page, 1UL, false)]   // the first 64 KiB stay unmapped
    [InlineData(0UL, 1UL, false)]
    [InlineData(User + 1, 1UL, false)]                   // not page-aligned
    [InlineData(User, 0UL, false)]                       // no pages
    [InlineData(Limit - 2 * Page, 1UL, true)]
    [InlineData(Limit - 2 * Page, 2UL, false)]           // the last page stays unmapped (#239)
    [InlineData(Limit - Page, 1UL, false)]
    [InlineData(Limit - Page, 2UL, false)]               // past the limit
    [InlineData(Limit, 1UL, false)]
    [InlineData(User, ulong.MaxValue / Page, false)]     // would wrap
    [InlineData(Kernel, 1UL, false)]
    public void ContainsPagesOnlyInsideTheUserHalf(ulong start, ulong pages, bool expected) =>
        Assert.Equal(expected, UserRange.ContainsPages(start, pages, Limit));

    [Theory]
    [InlineData(User, 16UL, true)]
    [InlineData(Limit - 16, 16UL, true)]
    [InlineData(Limit - 16, 17UL, false)]
    [InlineData(Limit - 1, 0UL, true)]
    [InlineData(Limit, 0UL, false)]
    [InlineData(User, ulong.MaxValue, false)]
    [InlineData(UserRange.Lowest - 1, 1UL, false)]
    public void ContainsBytesOnlyInsideTheUserHalf(ulong start, ulong length, bool expected) =>
        Assert.Equal(expected, UserRange.ContainsBytes(start, length, Limit));

    [Fact]
    public void HeldTablesComeBackOnlyWhenAskedForAndReadAsEmptyUntilThen()
    {
        var memory = _pool.Memory;
        var before = _pool.InUse;
        var tables = new ulong[3];
        HeldTables held = default;
        Assert.True(held.IsEmpty);
        for (var i = 0; i < tables.Length; i++)
        {
            tables[i] = memory.AllocateZeroedFrame();
            held.Add(memory, tables[i]);
        }

        Assert.Equal(before + tables.Length, _pool.InUse);
        foreach (var table in tables)
        {
            var first = _pool.Table(table)[0];
            Assert.False(X64PageTableFormat.IsValid(first) || Arm64PageTableFormat.IsValid(first) || Sv39PageTableFormat.IsValid(first) || Sv48PageTableFormat.IsValid(first));
        }

        held.Free(memory);
        Assert.True(held.IsEmpty);
        Assert.Equal(before, _pool.InUse);
    }

    [Fact]
    public void AsidPoolHandsOutEachOnceAndNeverZero()
    {
        var pool = new AsidPool(8);
        var seen = new HashSet<int>();
        for (var i = 0; i < 7; i++)
        {
            var asid = pool.Allocate();
            Assert.InRange(asid, 1, 7);
            Assert.True(seen.Add(asid));
        }

        Assert.Equal(7, pool.InUse);
        Assert.Equal(AsidPool.Shared, pool.Allocate());     // empty: share ASID 0
        Assert.Equal(7, pool.InUse);
    }

    [Fact]
    public void AsidPoolReusesOnlyWhatWasReleased()
    {
        var pool = new AsidPool(4);
        var a = pool.Allocate();
        var b = pool.Allocate();
        var c = pool.Allocate();
        Assert.Equal(AsidPool.Shared, pool.Allocate());
        Assert.True(pool.Release(b));
        Assert.Equal(b, pool.Allocate());
        Assert.NotEqual(a, c);
        Assert.Equal(3, pool.InUse);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    public void AsidPoolRefusesToReleaseWhatItNeverGave(int asid)
    {
        var pool = new AsidPool(4);
        Assert.False(pool.Release(asid));
        var given = pool.Allocate();
        Assert.True(pool.Release(given));
        Assert.False(pool.Release(given));      // twice
        Assert.Equal(0, pool.InUse);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AsidPoolWithoutAsidsAlwaysShares(int count)
    {
        var pool = new AsidPool(count);
        Assert.Equal(AsidPool.Shared, pool.Allocate());
        Assert.Equal(0, pool.InUse);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void UserRootsCopyEveryKernelTopLevelEntry(string format)
    {
        switch (format)
        {
            case "x64": CopiesKernelHalf<X64PageTableFormat>(); break;
            case "arm64": CopiesKernelHalf<Arm64PageTableFormat>(); break;
            case "sv39": CopiesKernelHalf<Sv39PageTableFormat>(); break;
            default: CopiesKernelHalf<Sv48PageTableFormat>(); break;
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void UnmapKeepsKernelTablesUnderTheRootButFreesUserOnes(string format)
    {
        switch (format)
        {
            case "x64": KeepsKernelTopLevelTables<X64PageTableFormat>(); break;
            case "arm64": KeepsKernelTopLevelTables<Arm64PageTableFormat>(); break;
            case "sv39": KeepsKernelTopLevelTables<Sv39PageTableFormat>(); break;
            default: KeepsKernelTopLevelTables<Sv48PageTableFormat>(); break;
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void DestroyUserHalfFreesEveryLeafAndTableButNotTheKernelHalf(string format)
    {
        switch (format)
        {
            case "x64": DestroysUserHalf<X64PageTableFormat>(256); break;
            case "arm64": DestroysUserHalf<Arm64PageTableFormat>(512); break;
            case "sv39": DestroysUserHalf<Sv39PageTableFormat>(256); break;
            default: DestroysUserHalf<Sv48PageTableFormat>(256); break;
        }
    }

    [Fact]
    public void Arm64AcceptsTtbr0AddressesForUserRoots()
    {
        Assert.True(Arm64PageTableFormat.IsCanonical(User));
        Assert.True(Arm64PageTableFormat.IsCanonical(Kernel));
        Assert.False(Arm64PageTableFormat.IsCanonical(0x0001_0000_0000_0000));
        Assert.False(Arm64PageTableFormat.IsCanonical(0xFFFE_0000_0000_0000));
    }

    [Theory]
    // User data: EL0 and EL1 may write, nobody executes, tagged with the ASID (nG).
    [InlineData((uint)(PageFlags.Read | PageFlags.Write | PageFlags.User),
        Arm64PageTableFormat.ApUser | Arm64PageTableFormat.PrivilegedExecuteNever | Arm64PageTableFormat.UnprivilegedExecuteNever | Arm64PageTableFormat.NotGlobal)]
    // User code: read-only, EL0 may execute, EL1 never.
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute | PageFlags.User),
        Arm64PageTableFormat.ApReadOnly | Arm64PageTableFormat.ApUser | Arm64PageTableFormat.PrivilegedExecuteNever | Arm64PageTableFormat.NotGlobal)]
    // Kernel data, global: the same in every address space.
    [InlineData((uint)(PageFlags.Read | PageFlags.Write | PageFlags.Global),
        Arm64PageTableFormat.PrivilegedExecuteNever | Arm64PageTableFormat.UnprivilegedExecuteNever)]
    public void Arm64UserAndGlobalLeafBits(uint flagBits, ulong expected)
    {
        const ulong always = Arm64PageTableFormat.Valid | Arm64PageTableFormat.InnerShareable | Arm64PageTableFormat.AccessFlag | Arm64PageTableFormat.TableOrPage;
        Assert.Equal(0x1234_5000 | always | expected, Arm64PageTableFormat.EncodeLeaf(0x1234_5000, (PageFlags)flagBits, 0));
    }

    [Theory]
    [InlineData((uint)(PageFlags.Read | PageFlags.Write | PageFlags.User), X64PageTableFormat.Writable | X64PageTableFormat.UserAccessible)]
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute | PageFlags.User), X64PageTableFormat.UserAccessible)]
    public void X64UserLeavesAreNeverGlobal(uint flagBits, ulong expectedBits)
    {
        var entry = X64PageTableFormat.EncodeLeaf(0x1234_5000, (PageFlags)flagBits, 0);
        Assert.Equal(expectedBits, entry & (X64PageTableFormat.Writable | X64PageTableFormat.UserAccessible));
        Assert.Equal(0UL, entry & X64PageTableFormat.GlobalPage);
    }

    [Theory]
    [InlineData((uint)(PageFlags.Read | PageFlags.Write | PageFlags.User), SvEntry.Readable | SvEntry.Writable | SvEntry.Dirty | SvEntry.UserAccessible)]
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute | PageFlags.User), SvEntry.Readable | SvEntry.Executable | SvEntry.UserAccessible)]
    public void RiscVUserLeavesAreNeverGlobal(uint flagBits, ulong expected)
    {
        const ulong ppn = 0x12345UL << 10;
        Assert.Equal(ppn | SvEntry.Valid | SvEntry.Accessed | expected, Sv48PageTableFormat.EncodeLeaf(0x1234_5000, (PageFlags)flagBits, 0));
    }

    private void CopiesKernelHalf<TFormat>()
        where TFormat : IPageTableFormat
    {
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var kernelRoot));
        Assert.True(PageTableEditor<TFormat>.FillKernelHalf(memory, kernelRoot));
        Assert.Equal(1 + 256, _pool.InUse);
        Assert.True(PageTableEditor<TFormat>.FillKernelHalf(memory, kernelRoot));    // already filled: no more tables
        Assert.Equal(1 + 256, _pool.InUse);

        Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var userRoot));
        PageTableEditor<TFormat>.CopyKernelHalf(memory, kernelRoot, userRoot);
        var kernel = _pool.Table(kernelRoot.Value);
        var user = _pool.Table(userRoot.Value);
        for (var i = 0; i < 256; i++)
            Assert.Equal(0UL, user[i]);
        for (var i = 256; i < 512; i++)
        {
            Assert.True(TFormat.IsValid(kernel[i]));
            Assert.Equal(kernel[i], user[i]);
        }

        // A kernel mapping made after the copy is reached through either root.
        Assert.Equal(MapResult.Mapped, PageTableEditor<TFormat>.Map(memory, kernelRoot, new VirtAddr(Kernel), new PhysAddr(0x5000), PageFlags.Read, PageSize.Size4K));
        Assert.True(PageTableEditor<TFormat>.Translate(memory, userRoot, new VirtAddr(Kernel), out var physical, out _, out _));
        Assert.Equal(0x5000UL, physical.Value);
    }

    private void KeepsKernelTopLevelTables<TFormat>()
        where TFormat : IPageTableFormat
    {
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var root));
        var table = _pool.Table(root.Value);
        var kernelIndex = (int)((Kernel >> (12 + 9 * (TFormat.Levels - 1))) & 511);
        var userIndex = (int)((User >> (12 + 9 * (TFormat.Levels - 1))) & 511);

        Assert.Equal(MapResult.Mapped, PageTableEditor<TFormat>.Map(memory, root, new VirtAddr(Kernel), new PhysAddr(0x5000), PageFlags.Read, PageSize.Size4K));
        Assert.Equal(UnmapResult.Unmapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(Kernel), PageSize.Size4K));
        Assert.True(TFormat.IsValid(table[kernelIndex]));
        Assert.Equal(2, _pool.InUse);       // the root and the table under it; the lower levels went

        Assert.Equal(MapResult.Mapped, PageTableEditor<TFormat>.Map(memory, root, new VirtAddr(User), new PhysAddr(0x6000), PageFlags.Read | PageFlags.User, PageSize.Size4K));
        Assert.Equal(UnmapResult.Unmapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(User), PageSize.Size4K));
        Assert.False(TFormat.IsValid(table[userIndex]));
        Assert.Equal(2, _pool.InUse);
    }

    private void DestroysUserHalf<TFormat>(int userEntries)
        where TFormat : IPageTableFormat
    {
        // x64 and riscv64 user roots share the kernel half by copy; an arm64 user root (TTBR0) is all user.
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var userRoot));
        if (userEntries == 256)
        {
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var kernelRoot));
            Assert.True(PageTableEditor<TFormat>.FillKernelHalf(memory, kernelRoot));
            PageTableEditor<TFormat>.CopyKernelHalf(memory, kernelRoot, userRoot);
        }

        var before = _pool.InUse;

        var expected = new List<(ulong, ulong)>();
        for (ulong i = 0; i < 3; i++)
        {
            var frame = 0x10_0000 + i * Page;
            Assert.Equal(MapResult.Mapped, PageTableEditor<TFormat>.Map(memory, userRoot, new VirtAddr(User + i * Page), new PhysAddr(frame), PageFlags.Read | PageFlags.User, PageSize.Size4K));
            expected.Add((frame, Page));
        }

        // Far apart, in another top-level entry, and a 2 MiB leaf.
        Assert.Equal(MapResult.Mapped, PageTableEditor<TFormat>.Map(memory, userRoot, new VirtAddr(0x0000_0020_0000_0000), new PhysAddr(0x40_0000), PageFlags.Read | PageFlags.User, PageSize.Size2M));
        expected.Add((0x40_0000, Large));
        Assert.True(_pool.InUse > before);

        var kernelEntries = new ulong[256];
        for (var i = 0; i < 256; i++)
            kernelEntries[i] = _pool.Table(userRoot.Value)[256 + i];

        PageTableEditor<TFormat>.DestroyUserHalf(memory, userRoot, userEntries, &RecordLeaf);

        Assert.Equal(before, _pool.InUse);  // every user table back; the root itself is the caller's
        Assert.Equal(expected.OrderBy(e => e.Item1), _freed.OrderBy(e => e.Physical).Select(e => (e.Physical, e.Bytes)));
        var user = _pool.Table(userRoot.Value);
        for (var i = 0; i < userEntries; i++)
            Assert.Equal(0UL, user[i]);
        if (userEntries == 256)
        {
            for (var i = 0; i < 256; i++)
                Assert.Equal(kernelEntries[i], user[256 + i]);  // the shared kernel half is untouched
        }
    }

    private static void RecordLeaf(ulong physical, ulong bytes) => s_current!._freed.Add((physical, bytes));
}
