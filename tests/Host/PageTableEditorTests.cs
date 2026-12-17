using DotKernel.Hal.Arm64;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;
using DotKernel.Hal.RiscV64;
using DotKernel.Hal.X64;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The shared page-table walker over every format the kernel uses. Each case is written once and run per
/// format; the kernel's own address space (0xFFFF_FFFF_8000_0000) is canonical in all of them.
/// </summary>
[Collection(FramePoolCollection.Name)]
public sealed unsafe class PageTableEditorTests : IDisposable
{
    private const ulong Kernel = 0xFFFF_FFFF_8000_0000;
    private const ulong Page = 4096;
    private const ulong Large = 2 * 1024 * 1024;
    private const ulong Huge = 1024 * 1024 * 1024;

    private readonly FramePool _pool = new(128);

    public PageTableEditorTests()
    {
        X64PageTableFormat.GigabytePages = true;
        X64PageTableFormat.PageAttributeTable = true;
        SvEntry.PageBasedMemoryTypes = true;
    }

    public static TheoryData<string> Formats => ["x64", "arm64", "sv39", "sv48"];

    public void Dispose()
    {
        SvEntry.PageBasedMemoryTypes = false;
        _pool.Dispose();
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void MapsTranslatesAndUnmapsEverySizeAndReturnsEveryTableFrame(string format) => Run(format, new MapTranslateUnmap(_pool));

    [Theory]
    [MemberData(nameof(Formats))]
    public void RefusesMisalignedAndNonCanonicalAddresses(string format) => Run(format, new RefuseBadAddresses(_pool, format));

    [Theory]
    [MemberData(nameof(Formats))]
    public void NeverReplacesAMappingOrSplitsALargeOne(string format) => Run(format, new RefuseOverlaps(_pool));

    [Theory]
    [MemberData(nameof(Formats))]
    public void UnmapNeedsTheSizeThatWasMapped(string format) => Run(format, new UnmapSizes(_pool));

    [Theory]
    [MemberData(nameof(Formats))]
    public void UnmapFreesOnlyTablesItLeavesEmpty(string format) => Run(format, new FreeEmptyTablesOnly(_pool));

    [Theory]
    [MemberData(nameof(Formats))]
    public void RunningOutOfTableFramesLeavesNoHalfBuiltPath(string format) => Run(format, new OutOfTableMemory(_pool));

    [Theory]
    [MemberData(nameof(Formats))]
    public void DecodesTheFlagsItEncodes(string format) => Run(format, new FlagsRoundTrip(_pool, format));

    [Theory]
    [MemberData(nameof(Formats))]
    public void RefusesEveryWritableExecutableMapping(string format) => Run(format, new RefuseWriteExecute(_pool));

    [Fact]
    public void X64RefusesGigabytePagesWhenTheCpuLacksThem()
    {
        X64PageTableFormat.GigabytePages = false;
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<X64PageTableFormat>.TryCreateRoot(memory, out var root));
        Assert.Equal(MapResult.SizeUnsupported, Map<X64PageTableFormat>(root, 0xFFFF_FFFF_C000_0000, Huge, PageFlags.Read, PageSize.Size1G));
    }

    [Theory]
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute), X64PageTableFormat.Present | X64PageTableFormat.Accessed)]
    [InlineData((uint)(PageFlags.Read | PageFlags.Write), X64PageTableFormat.Present | X64PageTableFormat.Accessed | X64PageTableFormat.Writable | X64PageTableFormat.Dirty | X64PageTableFormat.NoExecute)]
    [InlineData((uint)(PageFlags.Read | PageFlags.User | PageFlags.Global), X64PageTableFormat.Present | X64PageTableFormat.Accessed | X64PageTableFormat.UserAccessible | X64PageTableFormat.GlobalPage | X64PageTableFormat.NoExecute)]
    public void X64LeafBits(uint flagBits, ulong expected)
    {
        var flags = (PageFlags)flagBits;
        Assert.Equal(0x1234_5000 | expected, X64PageTableFormat.EncodeLeaf(0x1234_5000, flags, 0));
        Assert.Equal(0x4000_0000 | expected | X64PageTableFormat.LargePage, X64PageTableFormat.EncodeLeaf(0x4000_0000, flags, 1));
    }

    [Fact]
    public void X64LargeLeafAddressIgnoresThePatBit()
    {
        var entry = X64PageTableFormat.EncodeLeaf(0x4000_0000, PageFlags.Read, 1) | (1UL << 12);
        Assert.Equal(0x4000_0000UL, X64PageTableFormat.Address(entry, 1));
    }

    [Theory]
    // Kernel code: read-only, executable by EL1 only.
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute), Arm64PageTableFormat.ApReadOnly | Arm64PageTableFormat.UnprivilegedExecuteNever | Arm64PageTableFormat.NotGlobal)]
    // Kernel data: writable, never executable.
    [InlineData((uint)(PageFlags.Read | PageFlags.Write), Arm64PageTableFormat.PrivilegedExecuteNever | Arm64PageTableFormat.UnprivilegedExecuteNever | Arm64PageTableFormat.NotGlobal)]
    // User code: EL0 may execute, EL1 never.
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute | PageFlags.User | PageFlags.Global), Arm64PageTableFormat.ApReadOnly | Arm64PageTableFormat.ApUser | Arm64PageTableFormat.PrivilegedExecuteNever)]
    public void Arm64LeafBits(uint flagBits, ulong expected)
    {
        var flags = (PageFlags)flagBits;
        const ulong always = Arm64PageTableFormat.Valid | Arm64PageTableFormat.InnerShareable | Arm64PageTableFormat.AccessFlag;
        Assert.Equal(0x1234_5000 | always | Arm64PageTableFormat.TableOrPage | expected, Arm64PageTableFormat.EncodeLeaf(0x1234_5000, flags, 0));
        Assert.Equal(0x4000_0000 | always | expected, Arm64PageTableFormat.EncodeLeaf(0x4000_0000, flags, 1));
    }

    [Theory]
    [InlineData((uint)(PageFlags.Read | PageFlags.Execute), SvEntry.Readable | SvEntry.Executable)]
    [InlineData((uint)(PageFlags.Read | PageFlags.Write), SvEntry.Readable | SvEntry.Writable | SvEntry.Dirty)]
    [InlineData((uint)(PageFlags.Write), SvEntry.Readable | SvEntry.Writable | SvEntry.Dirty)]
    [InlineData((uint)(PageFlags.Execute | PageFlags.User | PageFlags.Global), SvEntry.Executable | SvEntry.UserAccessible | SvEntry.GlobalMapping)]
    public void RiscVLeafBits(uint flagBits, ulong expected)
    {
        var flags = (PageFlags)flagBits;
        const ulong ppn = 0x12345UL << 10;
        Assert.Equal(ppn | SvEntry.Valid | SvEntry.Accessed | expected, Sv48PageTableFormat.EncodeLeaf(0x1234_5000, flags, 0));
    }

    [Theory]
    [InlineData((uint)PageFlags.CacheWriteBack, 0UL, 0UL)]
    [InlineData((uint)PageFlags.CacheWriteCombining, X64PageTableFormat.PatSmall | X64PageTableFormat.WriteThrough, X64PageTableFormat.PatLarge | X64PageTableFormat.WriteThrough)]
    [InlineData((uint)PageFlags.CacheUncached, X64PageTableFormat.CacheDisable | X64PageTableFormat.WriteThrough, X64PageTableFormat.CacheDisable | X64PageTableFormat.WriteThrough)]
    [InlineData((uint)PageFlags.CacheDevice, X64PageTableFormat.CacheDisable | X64PageTableFormat.WriteThrough, X64PageTableFormat.CacheDisable | X64PageTableFormat.WriteThrough)]
    public void X64CacheModesUseThePatIndexForTheLevel(uint mode, ulong smallBits, ulong largeBits)
    {
        const ulong cacheBits = X64PageTableFormat.PatSmall | X64PageTableFormat.PatLarge | X64PageTableFormat.CacheDisable | X64PageTableFormat.WriteThrough;
        var flags = PageFlags.Read | (PageFlags)mode;
        Assert.Equal(smallBits, X64PageTableFormat.EncodeLeaf(0x20_0000, flags, 0) & cacheBits);
        Assert.Equal(largeBits | X64PageTableFormat.LargePage, X64PageTableFormat.EncodeLeaf(0x20_0000, flags, 1) & (cacheBits | X64PageTableFormat.LargePage));
    }

    [Fact]
    public void X64WriteCombiningFallsBackToUncachedWithoutPat()
    {
        X64PageTableFormat.PageAttributeTable = false;
        var entry = X64PageTableFormat.EncodeLeaf(0x20_0000, PageFlags.Read | PageFlags.CacheWriteCombining, 0);
        Assert.Equal(PageFlags.CacheDevice, X64PageTableFormat.DecodeFlags(entry, 0) & PageFlags.CacheModeMask);
    }

    [Theory]
    [InlineData((uint)PageFlags.CacheWriteBack, 0UL)]
    [InlineData((uint)PageFlags.CacheWriteCombining, 1UL)]
    [InlineData((uint)PageFlags.CacheUncached, 1UL)]
    [InlineData((uint)PageFlags.CacheDevice, 2UL)]
    public void Arm64CacheModesSelectTheMairAttribute(uint mode, ulong attribute)
    {
        var entry = Arm64PageTableFormat.EncodeLeaf(0x20_0000, PageFlags.Read | PageFlags.Execute | (PageFlags)mode, 0);
        Assert.Equal(attribute, (entry & Arm64PageTableFormat.AttrIndexMask) >> 2);
        if (attribute == 2)
            Assert.Equal(Arm64PageTableFormat.PrivilegedExecuteNever | Arm64PageTableFormat.UnprivilegedExecuteNever,
                entry & (Arm64PageTableFormat.PrivilegedExecuteNever | Arm64PageTableFormat.UnprivilegedExecuteNever));
    }

    [Theory]
    [InlineData((uint)PageFlags.CacheWriteBack, 0UL)]
    [InlineData((uint)PageFlags.CacheWriteCombining, SvEntry.PbmtNonCacheable)]
    [InlineData((uint)PageFlags.CacheUncached, SvEntry.PbmtNonCacheable)]
    [InlineData((uint)PageFlags.CacheDevice, SvEntry.PbmtIo)]
    public void RiscVCacheModesUsePbmtOnlyWithSvpbmt(uint mode, ulong pbmt)
    {
        var flags = PageFlags.Read | PageFlags.Execute | (PageFlags)mode;
        var entry = Sv48PageTableFormat.EncodeLeaf(0x20_0000, flags, 0);
        Assert.Equal(pbmt, entry & SvEntry.PbmtMask);
        Assert.Equal(pbmt != SvEntry.PbmtIo, (entry & SvEntry.Executable) != 0);

        SvEntry.PageBasedMemoryTypes = false;
        Assert.Equal(0UL, Sv48PageTableFormat.EncodeLeaf(0x20_0000, flags, 0) & SvEntry.PbmtMask);
        Assert.Equal(0x20_0000UL, SvEntry.Address(entry));
    }

    private static MapResult Map<TFormat>(PhysAddr root, ulong virtualAddress, ulong physical, PageFlags flags, PageSize size)
        where TFormat : IPageTableFormat =>
        PageTableEditor<TFormat>.Map(CurrentMemory, root, new VirtAddr(virtualAddress), new PhysAddr(physical), flags, size);

    private static PageTableMemory CurrentMemory { get; set; }

    private static void Run<TCase>(string format, TCase testCase)
        where TCase : IFormatCase
    {
        CurrentMemory = testCase.Pool.Memory;
        switch (format)
        {
            case "x64": testCase.Run<X64PageTableFormat>(); break;
            case "arm64": testCase.Run<Arm64PageTableFormat>(); break;
            case "sv39": testCase.Run<Sv39PageTableFormat>(); break;
            case "sv48": testCase.Run<Sv48PageTableFormat>(); break;
            default: throw new ArgumentException(format, nameof(format));
        }
    }

    private interface IFormatCase
    {
        FramePool Pool { get; }

        void Run<TFormat>()
            where TFormat : IPageTableFormat;
    }

    private readonly struct MapTranslateUnmap(FramePool pool) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            var memory = pool.Memory;
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var root));
            (PageSize Size, ulong Virtual, ulong Physical)[] cases =
            [
                (PageSize.Size4K, Kernel + 0x5000, 0x8_0000),
                (PageSize.Size2M, Kernel + 0x4000_0000, 0x4020_0000),
                (PageSize.Size1G, 0xFFFF_FFFF_0000_0000, 0x1_0000_0000),
            ];
            foreach (var (size, virtualAddress, physical) in cases)
            {
                Assert.Equal(MapResult.Mapped, Map<TFormat>(root, virtualAddress, physical, PageFlags.Read | PageFlags.Write, size));
                Assert.True(PageTableEditor<TFormat>.Translate(memory, root, new VirtAddr(virtualAddress + 0x123), out var found, out var flags, out var foundSize));
                Assert.Equal(physical + 0x123, found.Value);
                Assert.Equal(size, foundSize);
                Assert.Equal(PageFlags.Read | PageFlags.Write, flags & (PageFlags.Read | PageFlags.Write | PageFlags.Execute));
            }

            foreach (var (size, virtualAddress, _) in cases)
            {
                Assert.Equal(UnmapResult.Unmapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(virtualAddress), size));
                Assert.False(PageTableEditor<TFormat>.Translate(memory, root, new VirtAddr(virtualAddress), out _, out _, out _));
            }

            // Only the root and the kernel tables directly under it, empty: user roots copy those (#29).
            AssertOnlyEmptyKernelTablesUnderRoot<TFormat>(pool, root);
        }
    }

    private readonly struct RefuseBadAddresses(FramePool pool, string format) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(pool.Memory, out var root));
            Assert.Equal(MapResult.Misaligned, Map<TFormat>(root, Kernel + 0x800, 0x8_0000, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(MapResult.Misaligned, Map<TFormat>(root, Kernel, 0x8_0800, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(MapResult.Misaligned, Map<TFormat>(root, Kernel + Page, 0x20_0000, PageFlags.Read, PageSize.Size2M));
            Assert.Equal(MapResult.Misaligned, Map<TFormat>(root, 0xFFFF_FFFF_0000_0000, Large, PageFlags.Read, PageSize.Size1G));

            var nonCanonical = format switch
            {
                "x64" or "sv48" => 0x0000_8000_0000_0000UL,
                "arm64" => 0x0001_0000_0000_0000UL,    // neither TTBR0's all-zero top nor TTBR1's all-one
                _ => 0xFFFF_0000_8000_0000UL,
            };
            Assert.Equal(MapResult.NotCanonical, Map<TFormat>(root, nonCanonical, 0x8_0000, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(1, pool.InUse);
        }
    }

    private readonly struct RefuseOverlaps(FramePool pool) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(pool.Memory, out var root));
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel, 0x8_0000, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(MapResult.AlreadyMapped, Map<TFormat>(root, Kernel, 0x9_0000, PageFlags.Read, PageSize.Size4K));

            // A table under the 2 MiB slot, and a 2 MiB leaf over a 4 KiB slot.
            Assert.Equal(MapResult.AlreadyMapped, Map<TFormat>(root, Kernel, 0x20_0000, PageFlags.Read, PageSize.Size2M));
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel + Large, 0x40_0000, PageFlags.Read, PageSize.Size2M));
            Assert.Equal(MapResult.AlreadyMapped, Map<TFormat>(root, Kernel + Large + Page, 0x9_0000, PageFlags.Read, PageSize.Size4K));
        }
    }

    private readonly struct UnmapSizes(FramePool pool) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            var memory = pool.Memory;
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var root));
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel, 0x8_0000, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel + Large, 0x40_0000, PageFlags.Read, PageSize.Size2M));

            Assert.Equal(UnmapResult.SizeMismatch, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(Kernel), PageSize.Size2M));
            Assert.Equal(UnmapResult.SizeMismatch, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(Kernel + Large + Page), PageSize.Size4K));
            Assert.Equal(UnmapResult.NotMapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(Kernel + Page), PageSize.Size4K));
            Assert.Equal(UnmapResult.NotMapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(0xFFFF_FFFF_0000_0000), PageSize.Size1G));
        }
    }

    private readonly struct FreeEmptyTablesOnly(FramePool pool) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            var memory = pool.Memory;
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var root));
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel, 0x8_0000, PageFlags.Read, PageSize.Size4K));
            var afterFirst = pool.InUse;
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel + Page, 0x9_0000, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(afterFirst, pool.InUse);  // same table

            Assert.Equal(UnmapResult.Unmapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(Kernel), PageSize.Size4K));
            Assert.Equal(afterFirst, pool.InUse);  // still holds the second page
            Assert.True(PageTableEditor<TFormat>.Translate(memory, root, new VirtAddr(Kernel + Page), out _, out _, out _));

            Assert.Equal(UnmapResult.Unmapped, PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(Kernel + Page), PageSize.Size4K));
            Assert.Equal(2, pool.InUse);    // the root, and the kernel table under it, which stays (#29)
            AssertOnlyEmptyKernelTablesUnderRoot<TFormat>(pool, root);
        }
    }

    // After every kernel mapping is gone: each valid root entry is in the kernel half and leads to an empty table,
    // and those tables and the root are all the frames in use.
    private static void AssertOnlyEmptyKernelTablesUnderRoot<TFormat>(FramePool pool, PhysAddr root)
        where TFormat : IPageTableFormat
    {
        var top = TFormat.Levels - 1;
        var tables = 0;
        for (var i = 0; i < 512; i++)
        {
            var entry = pool.Table(root.Value)[i];
            if (!TFormat.IsValid(entry))
                continue;
            Assert.True(i >= 256);
            Assert.False(TFormat.IsLeaf(entry, top));
            var child = pool.Table(TFormat.Address(entry, top));
            for (var j = 0; j < 512; j++)
                Assert.Equal(0UL, child[j]);
            tables++;
        }

        Assert.Equal(1 + tables, pool.InUse);
    }

    private readonly struct OutOfTableMemory(FramePool pool) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            var memory = pool.Memory;
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var root));

            // Enough for all but the last table on the path.
            pool.AllocationsLeft = TFormat.Levels - 2;
            Assert.Equal(MapResult.OutOfTableMemory, Map<TFormat>(root, Kernel, 0x8_0000, PageFlags.Read, PageSize.Size4K));
            Assert.Equal(1, pool.InUse);
            for (var i = 0; i < 512; i++)
                Assert.Equal(0UL, pool.Table(root.Value)[i]);

            pool.AllocationsLeft = null;
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, Kernel, 0x8_0000, PageFlags.Read, PageSize.Size4K));
        }
    }

    private readonly struct RefuseWriteExecute(FramePool pool) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            var memory = pool.Memory;
            Assert.True(PageTableEditor<TFormat>.TryCreateRoot(memory, out var root));
            foreach (var size in new[] { PageSize.Size4K, PageSize.Size2M, PageSize.Size1G })
            {
                var flags = PageFlags.Read | PageFlags.Write | PageFlags.Execute;
                Assert.Equal(MapResult.WriteAndExecute, Map<TFormat>(root, 0xFFFF_FFFF_0000_0000, 0x4000_0000, flags, size));
                Assert.Equal(MapResult.WriteAndExecute, Map<TFormat>(root, 0xFFFF_FFFF_0000_0000, 0x4000_0000, flags | PageFlags.User | PageFlags.CacheDevice, size));
            }

            Assert.Equal(1, pool.InUse);   // nothing was built
            Assert.Equal(MapResult.Mapped, Map<TFormat>(root, 0xFFFF_FFFF_0000_0000, 0x4000_0000, PageFlags.Read | PageFlags.Execute, PageSize.Size4K));
        }
    }

    private readonly struct FlagsRoundTrip(FramePool pool, string format) : IFormatCase
    {
        public FramePool Pool => pool;

        public void Run<TFormat>()
            where TFormat : IPageTableFormat
        {
            var readImplied = format is "x64" or "arm64";
            PageFlags[] modes = [PageFlags.CacheWriteBack, PageFlags.CacheWriteCombining, PageFlags.CacheUncached, PageFlags.CacheDevice];
            foreach (var mode in modes)
            {
                for (var bits = 0u; bits < 32; bits++)
                {
                    var flags = (PageFlags)bits | mode;
                    if ((flags & (PageFlags.Read | PageFlags.Write | PageFlags.Execute)) == 0)
                        continue;
                    var expected = (PageFlags)bits;
                    if (readImplied || (flags & PageFlags.Write) != 0)
                        expected |= PageFlags.Read;
                    var expectedMode = ExpectedMode(format, mode);
                    if (expectedMode == PageFlags.CacheDevice && format != "x64")
                        expected &= ~PageFlags.Execute;   // device memory is never executable
                    expected |= expectedMode;

                    for (var level = 0; level <= 1; level++)
                        Assert.Equal(expected, TFormat.DecodeFlags(TFormat.EncodeLeaf(0x20_0000, flags, level), level));
                }
            }
        }

        // What each format can tell apart: x64 decodes UC as Device; arm64 and riscv64 share one
        // non-cacheable type for write-combining and uncached; riscv64 without Svpbmt has only PMA.
        private static PageFlags ExpectedMode(string format, PageFlags mode) => (format, mode) switch
        {
            ("x64", PageFlags.CacheUncached) => PageFlags.CacheDevice,
            ("arm64" or "sv39" or "sv48", PageFlags.CacheUncached) => PageFlags.CacheWriteCombining,
            _ => mode,
        };
    }
}
