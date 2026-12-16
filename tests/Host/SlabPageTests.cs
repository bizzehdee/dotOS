using DotKernel.Core.Mm;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class SlabPageTests
{
    private const ulong Key = 0x1000;

    [Fact]
    public void TheHeaderIsTheSizeTheSlotsStartAfter()
    {
        Assert.Equal((int)SlabPage.FirstSlotOffset, sizeof(SlabPage.Header));
        Assert.Equal(0, (int)SlabPage.FirstSlotOffset % 16);
    }

    [Theory]
    [InlineData(16u, 251u)]
    [InlineData(32u, 125u)]
    [InlineData(2048u, 1u)]
    public void HoldsAsManySlotsAsFitAfterTheHeader(uint slotSize, uint expected)
    {
        using var page = Page();
        SlabPage.Initialise(page.Address, Key, slotSize);
        var taken = new HashSet<ulong>();
        while (SlabPage.TryTake(page.Address, out var slot))
        {
            Assert.True(taken.Add(slot));
            Assert.Equal(0UL, (slot - page.Address - SlabPage.FirstSlotOffset) % slotSize);
            Assert.True(slot + slotSize <= page.Address + SlabPage.PageSize);
        }

        Assert.Equal((int)expected, taken.Count);
        Assert.Equal(expected, SlabPage.At(page.Address)->InUse);
    }

    [Fact]
    public void ASlotGivenBackIsZeroedAndTakenFirst()
    {
        using var page = Page();
        SlabPage.Initialise(page.Address, Key, 64);
        Assert.True(SlabPage.TryTake(page.Address, out var first));
        Assert.True(SlabPage.TryTake(page.Address, out _));
        for (var i = 0; i < 8; i++)
            ((ulong*)first)[i] = 0xFFFF_FFFF_FFFF_FFFF;

        Assert.Equal(SlabGiveResult.Freed, SlabPage.Give(page.Address, first));
        Assert.True(SlabPage.TryTake(page.Address, out var again));
        Assert.Equal(first, again);
        for (var i = 0; i < 8; i++)
            Assert.Equal(0UL, ((ulong*)again)[i]);
    }

    [Fact]
    public void RefusesASlotGivenBackTwiceOrAnAddressThatIsNotASlot()
    {
        using var page = Page();
        SlabPage.Initialise(page.Address, Key, 64);
        Assert.True(SlabPage.TryTake(page.Address, out var slot));

        Assert.Equal(SlabGiveResult.NotASlot, SlabPage.Give(page.Address, slot + 8));
        Assert.Equal(SlabGiveResult.NotASlot, SlabPage.Give(page.Address, page.Address + 8));
        Assert.Equal(SlabGiveResult.NotASlot, SlabPage.Give(page.Address, page.Address + SlabPage.PageSize - 16));
        Assert.Equal(SlabGiveResult.Freed, SlabPage.Give(page.Address, slot));
        Assert.Equal(SlabGiveResult.AlreadyFree, SlabPage.Give(page.Address, slot));
        Assert.Equal(0, SlabPage.At(page.Address)->InUse);
    }

    private static NativeBuffer Page() => new((int)SlabPage.PageSize, (int)SlabPage.PageSize);
}
