using DotKernel.Hal.X64;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>Which protections from speculative execution the kernel chooses for an x64 CPU, and the page-table roots that one of them needs (#113).</summary>
public sealed class SpeculationTests
{
    private const uint Leaf7Ibrs = 1u << 26, Leaf7Stibp = 1u << 27;
    private const uint AmdBarrier = 1u << 12, AmdIbrs = 1u << 14, AmdStibp = 1u << 15, AmdIbrsStaysOn = 1u << 16;
    private const ulong RdclNo = 1, IbrsAll = 2;

    [Fact]
    public void AnOldIntelCpuGetsTablesWithoutTheKernelAndIbrsOnEachEntry()
    {
        var chosen = X64Speculation.Choose(new X64SpeculationFacts { IsIntel = true, Leaf7Edx = Leaf7Ibrs | Leaf7Stibp, HasThreads = true });
        Assert.True(chosen.IsolatesPrograms);
        Assert.Equal(BranchGuard.IbrsOnEntry, chosen.Guard);
        Assert.True(chosen.HasBarrier);
        Assert.True(chosen.GuardsNeighbours);
        Assert.Equal(X64Speculation.ControlIbrs | X64Speculation.ControlStibp, chosen.Control);
    }

    [Fact]
    public void ANewIntelCpuKeepsIbrsOnAndNeedsNoTablesOfItsOwn()
    {
        var chosen = X64Speculation.Choose(new X64SpeculationFacts { IsIntel = true, Leaf7Edx = Leaf7Ibrs, Leaf7Sub2Edx = 1u << 4, ArchCapabilities = RdclNo | IbrsAll });
        Assert.False(chosen.IsolatesPrograms);
        Assert.Equal(BranchGuard.Ibrs, chosen.Guard);
        Assert.False(chosen.GuardsNeighbours);
        Assert.Equal(X64Speculation.ControlIbrs | X64Speculation.ControlHistory, chosen.Control);
    }

    [Theory]
    [InlineData(AmdBarrier | AmdIbrs | AmdStibp, 0u, nameof(BranchGuard.IbrsOnEntry), X64Speculation.ControlIbrs | X64Speculation.ControlStibp)]
    [InlineData(AmdBarrier | AmdIbrs | AmdStibp | AmdIbrsStaysOn, 0u, nameof(BranchGuard.Ibrs), X64Speculation.ControlIbrs | X64Speculation.ControlStibp)]
    [InlineData(AmdBarrier | AmdIbrs | AmdStibp | AmdIbrsStaysOn, 1u << 8, nameof(BranchGuard.AutomaticIbrs), X64Speculation.ControlStibp)]
    public void AnAmdCpuNeverNeedsTablesOfItsOwn(uint leaf8, uint leaf21, string guard, uint control)
    {
        var chosen = X64Speculation.Choose(new X64SpeculationFacts { IsAmd = true, ExtendedLeaf8Ebx = leaf8, ExtendedLeaf21Eax = leaf21, HasThreads = true });
        Assert.False(chosen.IsolatesPrograms);
        Assert.Equal(guard, chosen.Guard.ToString());
        Assert.True(chosen.HasBarrier);
        Assert.Equal(control, chosen.Control);
    }

    /// <summary>A CPU of a vendor nobody knows may have any weakness, and an MSR it does not name is not written.</summary>
    [Fact]
    public void ACpuThatSaysNothingIsTakenToBeAffected()
    {
        var chosen = X64Speculation.Choose(default);
        Assert.True(chosen.IsolatesPrograms);
        Assert.Equal(BranchGuard.None, chosen.Guard);
        Assert.False(chosen.HasBarrier);
        Assert.Equal(0u, chosen.Control);
    }

    [Fact]
    public void TheTwoRootsNeverShareAPcid()
    {
        const ulong root = 0x1234_4000, keep = 1UL << 63;
        Assert.Equal(root, X64RootPair.Kernel(root, 0, hasPcids: false));
        Assert.Equal(root + 4096, X64RootPair.Program(root, 0, hasPcids: false));

        Assert.Equal(root | 5 | keep, X64RootPair.Kernel(root, 5, hasPcids: true));
        Assert.Equal((root + 4096) | 0x805 | keep, X64RootPair.Program(root, 5, hasPcids: true));
        Assert.Equal((root + 4096) | 0xFFF | keep, X64RootPair.Program(root, X64RootPair.PcidCount - 1, hasPcids: true));

        // PCID 0 is shared by address spaces: what the last one left has to go each time.
        Assert.Equal((root + 4096) | 0x800, X64RootPair.Program(root, 0, hasPcids: true));
        Assert.Equal(root | 5, X64RootPair.Flushing(X64RootPair.Kernel(root, 5, hasPcids: true)));
    }
}
