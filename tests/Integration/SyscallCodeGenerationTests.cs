using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The syscall number's clamp (src/Kernel/Core/Syscalls/SyscallTable.cs, #28) is the Spectre v1 mitigation for the
/// syscall table, so it must hold in the machine code, not only in the C#: no conditional branch the CPU could
/// mispredict. Read from each built kernel, so a JIT change that turns the mask into a compare and branch fails here.
/// </summary>
public sealed class SyscallCodeGenerationTests
{
    private const string ClampSymbol = "DotKernel_Kernel_DotKernel_Core_Syscalls_SyscallTable__Clamp";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheClampHasNoConditionalBranch(string arch)
    {
        var clamp = await KernelDisassembly.DisassembleAsync(arch, ClampSymbol);

        var branches = clamp.Where(i => IsConditionalBranch(arch, i.Split(' ')[0])).ToList();
        Assert.True(branches.Count == 0, $"{arch}: the clamp branches:\n" + string.Join("\n", clamp));
    }

    private static bool IsConditionalBranch(string arch, string mnemonic) => arch switch
    {
        "x64" => (mnemonic.StartsWith('j') && mnemonic is not ("jmp" or "jmpq")) || mnemonic.StartsWith("loop", StringComparison.Ordinal),
        "arm64" => mnemonic.StartsWith("b.", StringComparison.Ordinal) || mnemonic is "cbz" or "cbnz" or "tbz" or "tbnz",
        _ => mnemonic is "beq" or "bne" or "blt" or "bge" or "bltu" or "bgeu" or "beqz" or "bnez" or "blez" or "bgez"
            or "bltz" or "bgtz" or "bgt" or "ble" or "bgtu" or "bleu",
    };
}
