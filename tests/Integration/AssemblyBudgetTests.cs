using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Assembly only where C# cannot do the job (plan §21, decided 2026-12-17): each architecture's assembly, kernel and
/// user runtime together, may not grow past its budget. Counted: lines holding an instruction, with comments, labels on
/// their own and assembler directives (lines starting with '.') left out. When a change removes assembly, lower the
/// budget to the new count in the same change; raising it needs a reason recorded in the commit.
/// </summary>
public sealed partial class AssemblyBudgetTests
{
    // Instruction lines per architecture directory, as of 2026-12-17 (M7, before the reduction task #114). Raised once since:
    // +5 x64, +2 arm64, +5 riscv64 for dk_syscall6 storing the IPC result registers (#35): the register ABI cannot be
    // read back in C#. +7 x64, +9 arm64, +10 riscv64 for the user runtime's threads (#42): dk_thread_finish ends a thread
    // after closing its own stack, so it may touch no memory, and dk_current_thread_slot reaches TLS through the thread
    // pointer; the three-argument dk_syscall went. +7 x64, +7 arm64, +13 riscv64 for the GC (#43): dk_gc_save_registers
    // stores the collecting thread's callee-saved registers, which C# cannot name. +10 x64 for RhpStackProbe (#46): RyuJIT
    // calls it with its own register contract (r11) before a frame larger than 0x3000 bytes.
    private static readonly Dictionary<string, int> Budgets = new()
    {
        ["X64"] = 884,
        ["Arm64"] = 1017,
        ["RiscV64"] = 1074,
        ["Common"] = 0,
    };

    public static TheoryData<string> Directories => ["X64", "Arm64", "RiscV64", "Common"];

    [Theory]
    [MemberData(nameof(Directories))]
    public void AssemblyStaysWithinItsBudget(string directory)
    {
        var count = InstructionLines(directory);
        Assert.True(count <= Budgets[directory],
            $"{directory}: {count} instruction lines of assembly, over the budget of {Budgets[directory]}. Assembly is only for what C# "
            + "cannot do (plan §21); move logic into C#, or record why it must be assembly and raise the budget with that reason.");
    }

    /// <summary>The kernel's Hal/&lt;directory&gt;/*.S and, for an architecture, the user runtime's src/User/Runtime/&lt;directory&gt;/*.S.</summary>
    public static int InstructionLines(string directory)
    {
        var root = RepositoryLayout.RepositoryRoot;
        var files = new List<string>();
        foreach (var folder in new[] { Path.Combine(root, "src", "Kernel", "Hal", directory), Path.Combine(root, "src", "User", "Runtime", directory) })
        {
            if (Directory.Exists(folder))
                files.AddRange(Directory.GetFiles(folder, "*.S"));
        }

        return files.Sum(f => CountInstructions(File.ReadAllText(f)));
    }

    private static int CountInstructions(string source)
    {
        var withoutBlockComments = BlockComment().Replace(source, m => new string('\n', m.Value.Count(c => c == '\n')));
        var count = 0;
        foreach (var raw in withoutBlockComments.Split('\n'))
        {
            var line = raw.Trim();
            var comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
                line = line[..comment].Trim();
            if (line.StartsWith('#'))
                continue;
            line = LeadingLabels().Replace(line, string.Empty).Trim();
            if (line.Length == 0 || line.StartsWith('.'))
                continue;
            count++;
        }

        return count;
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    // "label:" or "1:" before an instruction, or alone.
    [GeneratedRegex(@"^([A-Za-z_.$][\w.$]*|[0-9]+):\s*")]
    private static partial Regex LeadingLabels();
}
