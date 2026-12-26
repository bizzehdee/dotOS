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
        Assert.Equal(StartInfo.AddressBitsOffset, (int)Marshal.OffsetOf<StartInfo>(nameof(StartInfo.AddressBits)));
        Assert.Equal(StartInfo.BootVolumeOffset, (int)Marshal.OffsetOf<StartInfo>(nameof(StartInfo.BootVolume)));
        Assert.Equal(StartInfo.BootVolumeOffset + 16, Marshal.SizeOf<StartInfo>());
    }

    [Fact]
    public void ThreadRegistersHoldTheGeneralRegistersThenPcSpFlagsAndTls()
    {
        Assert.Equal(ThreadRegisters.Size, Marshal.SizeOf<ThreadRegisters>());
        Assert.Equal(36 * 8, ThreadRegisters.Size);
        Assert.Equal(32 * 8, (int)Marshal.OffsetOf<ThreadRegisters>(nameof(ThreadRegisters.ProgramCounter)));
        Assert.Equal(33 * 8, (int)Marshal.OffsetOf<ThreadRegisters>(nameof(ThreadRegisters.StackPointer)));
        Assert.Equal(34 * 8, (int)Marshal.OffsetOf<ThreadRegisters>(nameof(ThreadRegisters.Flags)));
        Assert.Equal(35 * 8, (int)Marshal.OffsetOf<ThreadRegisters>(nameof(ThreadRegisters.ThreadPointer)));
    }

    [Fact]
    public void AnExceptionMessageFitsWithItsRegisters()
    {
        Assert.Equal(MessageInfo.RegisterWords + ThreadRegisters.Words, ExceptionMessage.Words);
        Assert.True(ExceptionMessage.Words <= MessageInfo.MaxWords);
        Assert.True(MessageInfo.IsValid(MessageInfo.Make(ExceptionMessage.Label, ExceptionMessage.Words, 0)));
        Assert.Equal(ExceptionMessage.Label, MessageInfo.Label(MessageInfo.Make(ExceptionMessage.Label, 0, 0)));
    }

    [Fact]
    public void StatusValuesArePermanent()
    {
        Assert.Equal(9UL, (ulong)Status.PeerDied);
        Assert.Equal(10UL, (ulong)Status.WouldBlock);
        Assert.Equal(11UL, (ulong)Status.TimedOut);
        Assert.Equal(12UL, (ulong)Status.NotFound);
        Assert.Equal(13UL, (ulong)Status.AlreadyExists);
        Assert.Equal(14UL, (ulong)Status.DeviceRemoved);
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
