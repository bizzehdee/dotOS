using System.Runtime.InteropServices;
using DotKernel.Abi;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The ABI structures' layouts that code relies on by offset: the user runtime's entry stubs and the kernel.</summary>
public sealed class AbiLayoutTests
{
    [Fact]
    public void StartInfoOffsetsMatchItsLayout()
    {
        Assert.Equal(48, (int)Marshal.OffsetOf<StartInfo>(nameof(StartInfo.Random)));
        Assert.Equal(StartInfo.InitialHandleCountOffset, (int)Marshal.OffsetOf<StartInfo>(nameof(StartInfo.InitialHandleCount)));
        Assert.Equal(StartInfo.InitialHandlesOffset, (int)Marshal.OffsetOf<StartInfo>(nameof(StartInfo.InitialHandles)));
    }

    [Fact]
    public void IpcBufferHasItsWordsThenItsCapabilities()
    {
        Assert.Equal(IpcBuffer.CapabilitiesOffset, (int)Marshal.OffsetOf<IpcBuffer>(nameof(IpcBuffer.Capabilities)));
        Assert.Equal(IpcBuffer.Bytes, Marshal.SizeOf<IpcBuffer>());
        Assert.True(IpcBuffer.Bytes <= 4096);
    }

    [Theory]
    [InlineData(0UL, 0, 0)]
    [InlineData(1UL, 4, 0)]
    [InlineData(0xFFFF_FFFF_FFFFUL, 132, 4)]
    public void MessageInfoRoundTrips(ulong label, int words, int capabilities)
    {
        var info = MessageInfo.Make(label, words, capabilities);
        Assert.Equal(label, MessageInfo.Label(info));
        Assert.Equal(words, MessageInfo.Words(info));
        Assert.Equal(capabilities, MessageInfo.Capabilities(info));
        Assert.True(MessageInfo.IsValid(info));
    }

    [Theory]
    [InlineData(133UL)]                 // too many words
    [InlineData(5UL << 8)]              // too many capabilities
    [InlineData(1UL << 12)]             // a reserved bit
    [InlineData(1UL << 15)]
    public void MessageInfoRefusesWhatIsOutOfRange(ulong info) => Assert.False(MessageInfo.IsValid(info));

    [Fact]
    public void NonBlockingIsBitElevenAndValid()
    {
        var info = MessageInfo.Make(3, 1, 0) | MessageInfo.NonBlocking;
        Assert.True(MessageInfo.IsValid(info));
        Assert.True(MessageInfo.IsNonBlocking(info));
        Assert.False(MessageInfo.IsNonBlocking(MessageInfo.Make(3, 1, 0)));
        Assert.Equal(3UL, MessageInfo.Label(info));
    }
}
