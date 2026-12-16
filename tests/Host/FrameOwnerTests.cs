using DotKernel.Core.Mm;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed class FrameOwnerTests
{
    [Fact]
    public void KindsAndIdsRoundTrip()
    {
        Assert.Equal(FrameOwnerKind.Free, FrameOwner.Free.Kind);
        Assert.Equal(0u, FrameOwner.Free.Value);
        Assert.Equal(FrameOwnerKind.Reserved, FrameOwner.Reserved.Kind);
        Assert.Equal(FrameOwnerKind.Kernel, FrameOwner.Kernel.Kind);

        var process = FrameOwner.Process(0x0ABC_DEF0);
        Assert.Equal(FrameOwnerKind.Process, process.Kind);
        Assert.Equal(0x0ABC_DEF0u, process.Id);
        Assert.True(FrameOwner.FromValue(process.Value).Is(process));
        Assert.Equal(FrameOwnerKind.Device, FrameOwner.Device(3).Kind);
    }

    [Fact]
    public void OwnersWithTheSameKindButDifferentIdsDiffer()
    {
        Assert.False(FrameOwner.Process(1).Is(FrameOwner.Process(2)));
        Assert.False(FrameOwner.Process(1).Is(FrameOwner.Device(1)));
        Assert.True(FrameOwner.Kernel.Is(FrameOwner.Kernel));
    }

    [Fact]
    public void AnIdTooLargeForTwentyEightBitsIsCut()
    {
        Assert.Equal(0x0FFF_FFFFu, FrameOwner.Process(0xFFFF_FFFF).Id);
        Assert.Equal(FrameOwnerKind.Process, FrameOwner.Process(0xFFFF_FFFF).Kind);
    }
}
