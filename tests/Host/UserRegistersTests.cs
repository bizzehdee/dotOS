using DotKernel.Abi;
using DotKernel.Core.Threading;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The check every register state passes before it is written into a thread's frame (#41).</summary>
public sealed unsafe class UserRegistersTests
{
    private const ulong UserLimit = 0x0000_8000_0000_0000;

    [Theory]
    [InlineData(0x1000UL, 0x2000UL, 0UL, true)]
    [InlineData(UserLimit - 1, UserLimit, UserLimit - 1, true)]        // sp may be the limit itself: an empty stack
    [InlineData(UserLimit, 0x2000UL, 0UL, false)]                      // pc at the limit
    [InlineData(0xFFFF_8000_0000_0000UL, 0x2000UL, 0UL, false)]        // a kernel pc
    [InlineData(0x1000UL, UserLimit + 8, 0UL, false)]                  // sp above the limit
    [InlineData(0x1000UL, 0x2000UL, UserLimit, false)]                 // TLS at the limit
    [InlineData(0x0000_8000_0000_1000UL, 0x2000UL, 0UL, false)]        // non-canonical on x64
    public void OnlyUserAddressesPass(ulong pc, ulong sp, ulong tls, bool valid)
    {
        var state = new ThreadRegisters { ProgramCounter = pc, StackPointer = sp, ThreadPointer = tls };
        Assert.Equal(valid, UserRegisters.IsValid(&state, UserLimit));
    }
}
