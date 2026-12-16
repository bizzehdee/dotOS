using System.Text;
using DotKernel.Hal.RiscV64;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class RiscVIsaTests
{
    [Fact]
    public void ReadsAnExtensionListAsQemuWritesIt()
    {
        var list = "i\0m\0a\0f\0d\0c\0h\0zicbom\0zicsr\0zifencei\0zba\0zbb\0zbc\0zbs\0sstc\0svadu\0";

        Assert.True(ParseList(list, out var extensions));

        Assert.Equal(RiscVExtension.Baseline, extensions & RiscVExtension.Baseline);
        Assert.Equal(
            RiscVExtension.Baseline | RiscVExtension.Zicbom | RiscVExtension.Zba | RiscVExtension.Zbb | RiscVExtension.Zbs | RiscVExtension.Sstc,
            extensions);
    }

    [Fact]
    public void AListWithoutZicsrDoesNotMeetTheBaseline()
    {
        Assert.True(ParseList("i\0m\0a\0f\0d\0c\0", out var extensions));
        Assert.NotEqual(RiscVExtension.Baseline, extensions & RiscVExtension.Baseline);
    }

    [Theory]
    [InlineData("rv64gc", (ulong)RiscVExtension.Baseline)]
    [InlineData("rv64imafdc", (ulong)RiscVExtension.Baseline)]
    [InlineData("RV64IMAFDCV", (ulong)(RiscVExtension.Baseline | RiscVExtension.V))]
    [InlineData("rv64imafdch_zicsr_zifencei_zba_zicond_svpbmt", (ulong)(RiscVExtension.Baseline | RiscVExtension.Zba | RiscVExtension.Zicond | RiscVExtension.Svpbmt))]
    [InlineData("rv64i2p1m2p0a2p1f2p2d2p2c2p0", (ulong)RiscVExtension.Baseline)]
    [InlineData("rv64imaczkr", (ulong)(RiscVExtension.I | RiscVExtension.Zicsr | RiscVExtension.Zifencei | RiscVExtension.M | RiscVExtension.A | RiscVExtension.C | RiscVExtension.Zkr))]
    [InlineData("rv64imafdc\0", (ulong)RiscVExtension.Baseline)]
    public void ReadsAnIsaString(string isa, ulong expected)
    {
        Assert.True(ParseString(isa, out var extensions));
        Assert.Equal((RiscVExtension)expected, extensions);
    }

    [Theory]
    [InlineData("rv32imafdc")]
    [InlineData("rv6")]
    [InlineData("rv64imafdc_zabcdefghijklmnopqrstuvwxyzabcdefgh")]
    [InlineData("rv64imafdc_zicé")]
    public void RejectsAMalformedIsaString(string isa) => Assert.False(ParseString(isa, out _));

    [Theory]
    [InlineData("i\0zabcdefghijklmnopqrstuvwxyzabcdefgh\0")]
    [InlineData("i\0zicé\0")]
    public void RejectsAMalformedExtensionList(string list) => Assert.False(ParseList(list, out _));

    private static bool ParseList(string list, out RiscVExtension extensions)
    {
        var bytes = Encoding.Latin1.GetBytes(list);
        fixed (byte* p = bytes)
            return RiscVIsa.TryParseExtensionList(p, (uint)bytes.Length, out extensions);
    }

    private static bool ParseString(string isa, out RiscVExtension extensions)
    {
        var bytes = Encoding.Latin1.GetBytes(isa);
        fixed (byte* p = bytes)
            return RiscVIsa.TryParseIsaString(p, (uint)bytes.Length, out extensions);
    }
}
