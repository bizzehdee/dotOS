using DotOS.Processes;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>How a crash report says where a program ended (#206): never where the program was in memory.</summary>
public class ProgramFaultTests
{
    private const ulong Load = 0x5555_1234_0000;
    private const ulong Bytes = 0x2_0000;
    private const string Build = "0123456789abcdef";

    [Theory]
    [InlineData(Load + 0x1234, 8UL, "#PF at +0x1234 of build 0123456789abcdef, address 0x8")]
    [InlineData(Load, null, "#PF at +0x0 of build 0123456789abcdef")]
    [InlineData(Load + Bytes - 1, Load + 0x10, "#PF at +0x1ffff of build 0123456789abcdef, address +0x10")]
    [InlineData(Load + Bytes, null, "#PF at 0x555512360000")]
    [InlineData(0UL, 0UL, "#PF at 0x0, address 0x0")]
    [InlineData(ulong.MaxValue, ulong.MaxValue, "#PF at 0xffffffffffffffff, address 0xffffffffffffffff")]
    public void AFaultHasItsPlaceInTheProgram(ulong pc, ulong? address, string expected) =>
        Assert.Equal(expected, ProgramFault.Describe(2, "#PF", pc, address, Load, Bytes, Build));

    [Fact]
    public void WhatHasNoBuildOrNoFaultSaysSo()
    {
        Assert.Equal("#PF at +0x10 of build unknown", ProgramFault.Describe(2, "#PF", Load + 0x10, null, Load, Bytes, ""));
        Assert.Equal("exited", ProgramFault.Describe(1, "", 0, null, Load, Bytes, Build));
        Assert.Equal("killed", ProgramFault.Describe(3, "", 0, null, Load, Bytes, Build));
    }

    [Fact]
    public void ABuildIsItsBytesInOrder() => Assert.Equal("00a1ff10", ProgramFault.Hex([0x00, 0xA1, 0xFF, 0x10]));
}
