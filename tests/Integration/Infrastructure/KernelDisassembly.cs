using System.Text.RegularExpressions;
using Xunit;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>One function's instructions in a built kernel or user program, for the code-generation tests.</summary>
public static partial class KernelDisassembly
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The function's instructions, one per entry, with addresses dropped and whitespace collapsed. The whole image is
    /// disassembled: on riscv64, --disassemble-symbols stops at the first local .Lpcrel_hi label.
    /// </summary>
    public static Task<List<string>> DisassembleAsync(string arch, string symbol) => DisassembleAsync(arch, RepositoryLayout.KernelImage(arch), symbol);

    /// <summary>The same, in a user program's <paramref name="image"/>.</summary>
    public static async Task<List<string>> DisassembleAsync(string arch, string image, string symbol)
    {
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

        Assert.True(instructions.Count != 0, $"{arch}: {symbol} is not in {Path.GetFileName(image)} (inlined, or renamed by ILC).");
        return instructions;
    }

    // "ffffffff800075c0 <DotKernel_...__Wait>:"
    [GeneratedRegex(@"^[0-9a-f]+ <(?<name>[^>]+)>:$")]
    private static partial Regex LabelLine();

    // "ffffffff80006654:      \tlock": an address, a colon, then the instruction.
    [GeneratedRegex(@"^\s*[0-9a-f]+:\s+(?<text>\S.*)$")]
    private static partial Regex InstructionLine();
}
