using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The instructions that make the spinlock correct on weakly ordered CPUs (docs/toolchain.md, "Atomics and
/// locks"), read from each built kernel. The test host is x64, so QEMU cannot show a reordering on arm64 or
/// riscv64; these pin the mapping instead, and fail if a JIT update changes it. In particular .NET 11's
/// riscv64 JIT fences before a volatile load and not after it, so HalCpu.LoadAcquire adds the fence after.
/// </summary>
public sealed partial class LockCodeGenerationTests
{
    private const string WaitSymbol = "DotKernel_Kernel_DotKernel_Core_Sync_SpinLock__Wait";
    private const string UnlockSymbol = "DotKernel_Kernel_DotKernel_Core_Sync_SpinLock__Unlock";
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task X64TakesATicketWithLockXadd()
    {
        var wait = await DisassembleAsync("x64", WaitSymbol);

        Assert.True(wait.Any(i => i.StartsWith("xaddl", StringComparison.Ordinal)) && wait.Contains("lock"),
            "no lock xadd in the wait:\n" + string.Join("\n", wait));
    }

    [Fact]
    public async Task Arm64TakesATicketAtomicallyAndWaitsWithLoadAcquire()
    {
        var wait = await DisassembleAsync("arm64", WaitSymbol);
        var unlock = await DisassembleAsync("arm64", UnlockSymbol);

        Assert.Contains(wait, i => i.StartsWith("ldaxr", StringComparison.Ordinal));
        Assert.Contains(wait, i => i.StartsWith("stlxr", StringComparison.Ordinal));
        Assert.Contains("dmb ish", wait);
        Assert.True(wait.Count(i => i.StartsWith("ldar", StringComparison.Ordinal)) >= 1,
            "the wait does not read `serving` with ldar:\n" + string.Join("\n", wait));
        Assert.True(unlock.Any(i => i.StartsWith("stlr", StringComparison.Ordinal)),
            "the release does not write `serving` with stlr:\n" + string.Join("\n", unlock));
    }

    [Fact]
    public async Task RiscV64FencesAfterEveryLoadOfServing()
    {
        var wait = await DisassembleAsync("riscv64", WaitSymbol);
        var unlock = await DisassembleAsync("riscv64", UnlockSymbol);

        Assert.Contains(wait, i => i.StartsWith("amoadd.w.aqrl", StringComparison.Ordinal));
        var loads = IndexesOf(wait, IsServingAccess("lw"));
        Assert.NotEmpty(loads);
        foreach (var load in loads)
        {
            Assert.True(load + 1 < wait.Count && wait[load + 1] == "fence rw, rw",
                $"the load of `serving` at instruction {load} is not followed by fence rw, rw:\n" + string.Join("\n", wait));
        }

        var store = Assert.Single(IndexesOf(unlock, IsServingAccess("sw")));
        Assert.True(store > 0 && unlock[store - 1] == "fence rw, rw",
            "the store to `serving` is not preceded by fence rw, rw:\n" + string.Join("\n", unlock));
    }

    // `serving` is the lock's second int, 4 bytes in.
    private static Func<string, bool> IsServingAccess(string mnemonic) =>
        instruction => instruction.StartsWith(mnemonic + " ", StringComparison.Ordinal) && instruction.Contains(", 0x4(", StringComparison.Ordinal);

    private static List<int> IndexesOf(List<string> instructions, Func<string, bool> match) =>
        instructions.Select((instruction, index) => (instruction, index)).Where(x => match(x.instruction)).Select(x => x.index).ToList();

    // The function's instructions, one per entry, with addresses dropped and whitespace collapsed. The whole
    // image is disassembled: on riscv64, --disassemble-symbols stops at the first local .Lpcrel_hi label.
    private static async Task<List<string>> DisassembleAsync(string arch, string symbol)
    {
        var image = RepositoryLayout.KernelImage(arch);
        var result = await ExternalProcess.RunAsync("llvm-objdump",
            ["-d", "--no-show-raw-insn", "--x86-asm-syntax=att", image],
            RepositoryLayout.RepositoryRoot, ToolTimeout, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.Transcript);

        var instructions = new List<string>();
        var inside = false;
        foreach (var line in result.StandardOutput.Split('\n'))
        {
            var label = LabelLine().Match(line);
            if (label.Success)
            {
                var name = label.Groups["name"].Value;
                if (!name.StartsWith(".L", StringComparison.Ordinal))
                    inside = name == symbol;
                continue;
            }

            var instruction = InstructionLine().Match(line);
            if (inside && instruction.Success)
                instructions.Add(string.Join(' ', instruction.Groups["text"].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)));
        }

        Assert.True(instructions.Count != 0, $"{arch}: {symbol} is not in the kernel (inlined, or renamed by ILC).");
        return instructions;
    }

    // "ffffffff800075c0 <DotKernel_...__Wait>:"
    [GeneratedRegex(@"^[0-9a-f]+ <(?<name>[^>]+)>:$")]
    private static partial Regex LabelLine();

    // "ffffffff80006654:      \tlock": an address, a colon, then the instruction.
    [GeneratedRegex(@"^\s*[0-9a-f]+:\s+(?<text>\S.*)$")]
    private static partial Regex InstructionLine();
}
