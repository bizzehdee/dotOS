using DotKernel.Core.Power;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.X64;
using DotOS.Abi;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>What the CPUs do to save power (#102): which state is chosen, which there are, and what the speed registers get.</summary>
public sealed unsafe class CpuPowerTests
{
    private static readonly IdleState[] States = [new(1, 100), new(2, 1000), new(3, 10_000)];

    [Theory]
    [InlineData(PowerProfile.Balanced, 0, IdlePolicy.Shallowest)]
    [InlineData(PowerProfile.Balanced, -5, IdlePolicy.Shallowest)]
    [InlineData(PowerProfile.Balanced, 99, IdlePolicy.Shallowest)]
    [InlineData(PowerProfile.Balanced, 100, 0)]
    [InlineData(PowerProfile.Balanced, 9_999, 1)]
    [InlineData(PowerProfile.Balanced, long.MaxValue, 2)]
    [InlineData(PowerProfile.Saver, 49, IdlePolicy.Shallowest)]
    [InlineData(PowerProfile.Saver, 50, 0)]
    [InlineData(PowerProfile.Saver, 5_000, 2)]
    [InlineData(PowerProfile.Performance, long.MaxValue, IdlePolicy.Shallowest)]
    public void TheDeepestStateThatPaysOffIsChosen(PowerProfile profile, long expected, int chosen) =>
        Assert.Equal(chosen, IdlePolicy.Choose(States, expected, profile));

    [Fact]
    public void WithoutStatesItIsThePlainWait() => Assert.Equal(IdlePolicy.Shallowest, IdlePolicy.Choose([], long.MaxValue, PowerProfile.Saver));

    /// <summary>Smallest and largest speed, and the preference, each where the vendor has it: the first two are the other way round with AMD.</summary>
    [Theory]
    [InlineData(PowerProfile.Performance, 0x00)]
    [InlineData(PowerProfile.Balanced, 0x80)]
    [InlineData(PowerProfile.Saver, 0xC0)]
    public void TheCpuMayUseItsWholeRange(PowerProfile profile, uint preference)
    {
        // Intel: lowest 8, most efficient 11, guaranteed 24, highest 48.
        Assert.Equal((preference << 24) | 0x3008UL, X64Speed.HwpRequest(0x080B_1830, profile));
        // AMD: highest 0xA6, nominal 0x60, lowest non-linear 0x2A, lowest 0x0D.
        Assert.Equal((preference << 24) | 0x2AA6UL, X64Speed.CppcRequest(0xA660_2A0D, profile));
    }

    [Fact]
    public void MwaitIsAskedForTheStatesBelowC1()
    {
        Span<IdleState> states = stackalloc IdleState[8];
        // C0 and C1 with two variants, C2 with one, C3 with two, C7 with one.
        Assert.Equal(3, MwaitStates.Read(new CpuidResult { Ecx = 3, Edx = 0x1000_2122 }, states));
        Assert.Equal([0x10u, 0x20u, 0x60u], [states[0].Argument, states[1].Argument, states[2].Argument]);
        Assert.True(states[0].WorthwhileNanoseconds < states[1].WorthwhileNanoseconds && states[1].WorthwhileNanoseconds < states[2].WorthwhileNanoseconds);
        // As AMD's have it: C1 only, which hlt is.
        Assert.Equal(0, MwaitStates.Read(new CpuidResult { Ecx = 3, Edx = 0x11 }, states));
        Assert.Equal(0, MwaitStates.Read(new CpuidResult { Ecx = 0, Edx = 0x1111_1111 }, states));
        Assert.Equal(2, MwaitStates.Read(new CpuidResult { Ecx = 1, Edx = 0x1111_1111 }, states[..2]));
    }

    [Theory]
    [InlineData(IdleStateReader.PsciParameter, IdleStateReader.PsciLosesRegisters, 0x0001_0000)]
    [InlineData(IdleStateReader.PsciParameter, IdleStateReader.PsciLosesRegisters, 0x4000_0000)]
    [InlineData(IdleStateReader.SbiParameter, IdleStateReader.SbiLosesRegisters, unchecked((int)0x9000_0000))]
    public void OfTheDeviceTreeOnlyStatesThatKeepRegistersAndTimerCount(string parameter, uint losesRegisters, int losing)
    {
        var blob = new DeviceTreeBuilder().BeginNode("").BeginNode("cpus").Cell("#address-cells", 1).Cell("#size-cells", 0)
            .BeginNode("cpu@0").Property("device_type", "cpu\0"u8.ToArray()).Cell("reg", 0).Property("cpu-idle-states", [0, 0, 0, 13, 0, 0, 0, 10, 0, 0, 0, 11, 0, 0, 0, 12, 0, 0, 0, 99, 0, 0, 0, 14]).EndNode()
            .BeginNode("idle-states")
            .BeginNode("standby").Cell("phandle", 10).Cell(parameter, 1).Cell("min-residency-us", 200).EndNode()
            .BeginNode("loses").Cell("phandle", 11).Cell(parameter, (uint)losing).Cell("min-residency-us", 1500).EndNode()
            .BeginNode("stops").Cell("phandle", 12).Cell(parameter, 2).Cell("min-residency-us", 700).Property("local-timer-stop", []).EndNode()
            .BeginNode("deeper").Cell("phandle", 13).Cell(parameter, 3).Cell("min-residency-us", 900).EndNode()
            .BeginNode("silent").Cell("phandle", 14).Cell(parameter, 4).EndNode()
            .EndNode().EndNode().EndNode().Build();
        using var buffer = new NativeBuffer(blob.Length);
        buffer.Write(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCpuNode(0, out var cpu));
        Span<IdleState> states = stackalloc IdleState[8];
        Assert.Equal(2, IdleStateReader.Read(tree, cpu, parameter, losesRegisters, states));
        Assert.Equal([(1u, 200_000L), (3u, 900_000L)], [(states[0].Argument, states[0].WorthwhileNanoseconds), (states[1].Argument, states[1].WorthwhileNanoseconds)]);
        Assert.Equal(1, IdleStateReader.Read(tree, cpu, parameter, losesRegisters, states[..1]));
    }
}
