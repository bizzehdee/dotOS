using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The instructions that make written code visible to instruction fetch (#116), read from each built kernel. QEMU keeps the two
/// coherent, so leaving one out would fail only on real hardware.
/// </summary>
public sealed class InstructionCacheCodeTests
{
    private const string Hal = "DotKernel_Kernel_DotKernel_Hal_";

    [Fact]
    public async Task Arm64CleansToUnificationThenDropsEveryInstructionCache()
    {
        Assert.Equal(["dc cvau, x0", "ret"], await KernelDisassembly.DisassembleAsync("arm64", "dk_dcache_clean_pou"));

        // Arm ARM B2.2.5: the cleans complete, the caches everywhere are invalidated, that completes, and this CPU refetches.
        Assert.Equal(["dsb ish", "ic ialluis", "dsb ish", "isb", "ret"], await KernelDisassembly.DisassembleAsync("arm64", "dk_icache_synchronise"));
        Assert.Contains(await KernelDisassembly.DisassembleAsync("arm64", Hal + "Arm64_Arm64Mmu__CleanInstructions"),
            i => i.Contains("<dk_dcache_clean_pou>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RiscV64FencesInstructionFetchOnEachHart()
    {
        Assert.Equal(["fence.i", "ret"], await KernelDisassembly.DisassembleAsync("riscv64", "dk_fence_i"));

        // The target of the IPI runs it too, not only the hart that asks.
        Assert.Contains(await KernelDisassembly.DisassembleAsync("riscv64", "DotKernel_Kernel_DotKernel_Core_Mm_TlbShootdown__Serve"),
            i => i.Contains("<dk_fence_i>", StringComparison.Ordinal));
    }
}
