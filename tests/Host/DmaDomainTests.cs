using DotKernel.Core.Hardware;
using DotKernel.Hal.Contracts;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>What a device can reach through its IOMMU, and when (#73), with an IOMMU in memory that forgets nothing until it is told to.</summary>
[Collection(FramePoolCollection.Name)]
public sealed class DmaDomainTests : IDisposable
{
    private const uint Device = 0x0108;
    private const ulong Page = 4096;
    private const ulong Memory = 0x8000_0000;
    private const ulong Elsewhere = 0x12_3456_7000;

    private readonly FramePool _pool = new(64);
    private readonly FakeIommu _iommu;
    private readonly DmaDomain _domain;

    public DmaDomainTests()
    {
        _iommu = new FakeIommu(_pool, Device);
        _domain = new DmaDomain(_iommu, Device, 3, _pool.Memory);
    }

    public void Dispose()
    {
        _iommu.IsAnswering = true;
        _domain.TryEnd();
        _pool.Dispose();
    }

    [Fact]
    public void ADeviceReachesNothingBeforeItsDriverHasMemory()
    {
        Assert.Equal(0, _iommu.Attached);
        Assert.Equal(0, _pool.InUse);
        Assert.True(_domain.TryEnd());
    }

    [Fact]
    public void ADeviceReachesTheOpenPagesAndNoOthers()
    {
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 3, out var isAnswering));
        Assert.True(isAnswering);
        for (ulong i = 0; i < 3; i++)
            Assert.True(_iommu.Reaches(Memory + i * Page));
        Assert.False(_iommu.Reaches(Memory - Page));
        Assert.False(_iommu.Reaches(Memory + 3 * Page));

        Assert.True(_domain.TryOpen(new PhysAddr(Elsewhere), 1, out _));
        Assert.True(_iommu.Reaches(Elsewhere));
        Assert.Equal(1, _iommu.Attached);
    }

    [Fact]
    public void AClosedPageIsOutOfReachWhenCloseReturns()
    {
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 2, out _));
        Assert.True(_domain.TryOpen(new PhysAddr(Elsewhere), 1, out _));
        Assert.True(_domain.TryClose(new PhysAddr(Memory), 2));
        Assert.False(_iommu.Reaches(Memory));
        Assert.False(_iommu.Reaches(Memory + Page));
        Assert.True(_iommu.Reaches(Elsewhere));
    }

    [Fact]
    public void ATableIsGivenBackOnlyOnceTheIommuHasLetGoOfIt()
    {
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 1, out _));
        Assert.True(_domain.TryOpen(new PhysAddr(Elsewhere), 1, out _));
        var before = _pool.InUse;
        Assert.True(_domain.TryClose(new PhysAddr(Elsewhere), 1));
        Assert.Equal(before, _iommu.InUseAtFlush);
        Assert.True(_pool.InUse < before);
    }

    [Fact]
    public void NothingIsGivenBackWhenTheIommuDoesNotAnswer()
    {
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 1, out _));
        var before = _pool.InUse;
        _iommu.IsAnswering = false;
        Assert.False(_domain.TryClose(new PhysAddr(Memory), 1));
        Assert.False(_domain.TryEnd());
        Assert.Equal(before, _pool.InUse);
    }

    [Fact]
    public void WithoutMemoryForTheTablesNoPageIsOpen()
    {
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 1, out _));
        var before = _pool.InUse;

        // 512 pages from the middle of one table need another table: whatever is left, all of them are open or none.
        for (var left = 0; left < 3; left++)
        {
            _pool.AllocationsLeft = left;
            Assert.False(_domain.TryOpen(new PhysAddr(Elsewhere), 512, out var isAnswering));
            Assert.True(isAnswering);
            Assert.Equal(before, _pool.InUse);
            for (ulong i = 0; i < 512; i++)
                Assert.False(_iommu.Reaches(Elsewhere + i * Page));
        }

        _pool.AllocationsLeft = null;
        Assert.True(_iommu.Reaches(Memory));
        Assert.True(_domain.TryOpen(new PhysAddr(Elsewhere), 512, out _));
    }

    [Fact]
    public void WithoutAContextNoPageIsOpen()
    {
        _iommu.CanAttach = false;
        Assert.False(_domain.TryOpen(new PhysAddr(Memory), 1, out _));
        _iommu.CanAttach = true;
        Assert.True(_domain.TryOpen(new PhysAddr(Elsewhere), 1, out _));
        Assert.False(_iommu.Reaches(Memory));
    }

    [Fact]
    public void AnAddressPastWhatTheTablesHoldIsRefused()
    {
        Assert.False(_domain.TryOpen(new PhysAddr(1UL << 47), 1, out var isAnswering));
        Assert.True(isAnswering);
        Assert.Equal(0, _iommu.Attached);
    }

    [Fact]
    public void TheMsiPageIsOpenedOnceAndStays()
    {
        Assert.True(_domain.TryOpenForGood(new PhysAddr(Elsewhere), true, out _));
        Assert.True(_domain.TryOpenForGood(new PhysAddr(Elsewhere), true, out _));
        Assert.True(_iommu.Reaches(Elsewhere));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void AnIommuThatKeepsWhatIsAbsentIsFlushedAfterOpening(bool needsFlush, int flushes)
    {
        _iommu.OpeningNeedsFlush = needsFlush;
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 2, out _));
        Assert.Equal(flushes, _iommu.Flushes);
        if (!needsFlush)
            return;
        _iommu.IsAnswering = false;
        Assert.False(_domain.TryOpen(new PhysAddr(Elsewhere), 1, out var isAnswering));
        Assert.False(isAnswering);
    }

    [Fact]
    public void TheEndTakesEverythingBack()
    {
        Assert.True(_domain.TryOpen(new PhysAddr(Memory), 5, out _));
        Assert.True(_domain.TryOpenForGood(new PhysAddr(Elsewhere), true, out _));
        Assert.True(_domain.TryEnd());
        Assert.False(_iommu.Reaches(Memory));
        Assert.False(_iommu.Reaches(Elsewhere));
        Assert.Equal(0, _pool.InUse);
        Assert.Equal(0, _iommu.Attached);
    }
}
