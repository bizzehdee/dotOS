using DotKernel.Hal.RiscV64;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// Page tables built in a buffer that stands in for physical memory: physical page n is the buffer's
/// page n, and the "direct map" offset is the buffer's address.
/// </summary>
public sealed unsafe class SvPageTableTests
{
    private const ulong Valid = SvPageTable.PteValid;
    private const ulong Read = SvPageTable.PteRead;
    private const ulong Write = SvPageTable.PteWrite;
    private const ulong Execute = SvPageTable.PteExecute;
    private const ulong KernelText = 0xFFFF_FFFF_8000_1000;

    [Theory]
    [InlineData(SvPageTable.ModeSv39, 3)]
    [InlineData(SvPageTable.ModeSv48, 4)]
    [InlineData(SvPageTable.ModeSv57, 5)]
    public void FindsA4KiBLeafAtEveryDepth(ulong mode, int levels)
    {
        using var memory = new PhysicalMemory(levels + 1);
        var leaf = Pte(0x80001, Valid | Read | Execute);
        memory.Chain(KernelText, levels, finalLevel: 0, leaf);

        Assert.True(SvPageTable.TryFindLeaf(Satp(mode), KernelText, memory.DirectMapOffset, out var pte));
        Assert.Equal(leaf, pte);
    }

    [Theory]
    [InlineData(1, 0x200UL, true)]      // 2 MiB page, aligned to 512 frames
    [InlineData(1, 0x201UL, false)]     // misaligned
    [InlineData(2, 0x40000UL, true)]    // 1 GiB page, aligned to 512 x 512 frames
    [InlineData(2, 0x40200UL, false)]
    public void FindsAnAlignedSuperpageOnly(int level, ulong ppn, bool found)
    {
        using var memory = new PhysicalMemory(5);
        memory.Chain(KernelText, levels: 4, finalLevel: level, Pte(ppn, Valid | Read | Write));

        Assert.Equal(found, SvPageTable.TryFindLeaf(Satp(SvPageTable.ModeSv48), KernelText, memory.DirectMapOffset, out _));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(0)]
    public void AnInvalidEntryAtAnyLevelMeansNotMapped(int invalidLevel)
    {
        using var memory = new PhysicalMemory(5);
        memory.Chain(KernelText, levels: 4, finalLevel: 0, Pte(0x80001, Valid | Read), invalidLevel);

        Assert.False(SvPageTable.TryFindLeaf(Satp(SvPageTable.ModeSv48), KernelText, memory.DirectMapOffset, out _));
    }

    [Fact]
    public void AWriteOnlyEntryIsReservedAndNotALeaf()
    {
        using var memory = new PhysicalMemory(5);
        memory.Chain(KernelText, levels: 4, finalLevel: 0, Pte(0x80001, Valid | Write));

        Assert.False(SvPageTable.TryFindLeaf(Satp(SvPageTable.ModeSv48), KernelText, memory.DirectMapOffset, out _));
    }

    [Theory]
    [InlineData(SvPageTable.ModeSv48, 0x0000_8000_0000_0000UL)]   // bit 47 set, bits above clear
    [InlineData(SvPageTable.ModeSv39, 0xFFFF_0000_8000_0000UL)]   // a Sv48 kernel address under Sv39
    public void ANonCanonicalAddressIsNotMapped(ulong mode, ulong address)
    {
        using var memory = new PhysicalMemory(1);
        Assert.False(SvPageTable.TryFindLeaf(Satp(mode), address, memory.DirectMapOffset, out _));
    }

    [Theory]
    [InlineData(0UL)]       // Bare
    [InlineData(11UL)]      // reserved
    public void OnlySv39Sv48AndSv57AreWalked(ulong mode)
    {
        using var memory = new PhysicalMemory(1);
        Assert.False(SvPageTable.TryFindLeaf(Satp(mode), KernelText, memory.DirectMapOffset, out _));
    }

    private static ulong Satp(ulong mode) => (mode << 60) | 0;  // root table at physical page 0

    private static ulong Pte(ulong ppn, ulong flags) => (ppn << 10) | flags;

    private sealed class PhysicalMemory(int pages) : IDisposable
    {
        private const int PageSize = 4096;
        private readonly NativeBuffer _buffer = new(pages * PageSize);

        public ulong DirectMapOffset => _buffer.Address;

        // Tables on pages 0 (root) to levels - 1, linking down to finalLevel, where leaf goes. The entry
        // at invalidLevel, if any, is written without its valid bit.
        public void Chain(ulong address, int levels, int finalLevel, ulong leaf, int invalidLevel = -1)
        {
            var page = 0;
            for (var level = levels - 1; level >= finalLevel; level--)
            {
                var index = (int)((address >> (12 + 9 * level)) & 0x1FF);
                var entry = level == finalLevel ? leaf : Pte((ulong)(page + 1), Valid);
                if (level == invalidLevel)
                    entry &= ~Valid;
                _buffer.WriteU64(page * PageSize + index * 8, entry);
                page++;
            }
        }

        public void Dispose() => _buffer.Dispose();
    }
}
