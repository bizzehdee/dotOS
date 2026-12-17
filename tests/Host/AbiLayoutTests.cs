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
}
