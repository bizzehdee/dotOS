using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Assembly only where C# cannot do the job (plan §21, decided 2026-12-17): each architecture's assembly, kernel and
/// user runtime together, may not grow past its budget. Counted: lines holding an instruction, with comments, labels on
/// their own and assembler directives (lines starting with '.') left out. When a change removes assembly, lower the
/// budget to the new count in the same change; raising it needs a reason recorded in the commit.
/// </summary>
public sealed partial class AssemblyBudgetTests
{
    // Instruction lines per architecture directory. Set at M7 (2026-12-17) to 855, 999 and 1,046, and raised since for the
    // user runtime's syscall stub (#35), threads (#42), GC register save (#43) and x64 RhpStackProbe (#46), none of which
    // C# can do. Lowered by #114 (2026-12-19) from 884, 1,017 and 1,074: runs of saves, loads, fills and checks of
    // numbered registers became assembler loops and macros (Hal/<Arch>/Macros.S), one-instruction wrappers one LEAF line
    // each, every rewritten object byte-identical to the one before; and the status checks of user-syscalls moved to C#
    // (kernel-tests SyscallStatusTests), leaving only its register check in assembly. Raised by #54 (2026-12-19) from 654,
    // 644 and 515: x64 drivers' port I/O (in and out, six stubs as two macros, user runtime Ports.S); arm64's cache
    // maintenance for DMA (dc cvac, dc civac, dsb sy and reading ctr_el0); and on arm64 and riscv64 the branch that sends
    // a port I/O call to the runtime's failure path. C# can express none of them. Raised by #58 (2026-12-21) on arm64 from
    // 649: the PSCI call that restarts the machine, through hvc or smc (two stubs, four lines), which C# cannot express.
    // Raised by #116 (2026-12-22) from 653 and 516: making written code visible to instruction fetch, arm64's dc cvau and
    // ic ialluis with their barriers and riscv64's fence.i, which C# cannot express.
    // Raised by #63 (2026-12-22) on x64 from 669 and on riscv64 from 517: single register accesses of every width, which must
    // be one known instruction so that a fault in it can be told, the bounds of those stubs, and x64's 16-bit and 32-bit port
    // I/O. arm64 has the same stubs within its budget, since two old ones lost stack frames they did not need.
    // Raised by #73 (2026-12-26) on x64 from 681: clflush, for IOMMUs that do not look in the CPU's caches, which C# cannot express.
    // Raised by #101 (2026-12-30) from 682, 659 and 523: how a CPU that was off comes back, with paging off, below the kernel's addresses and without a
    // stack, so before any C# can run. x64 begins in real mode, and arm64 may have to come down from EL2 first. Also riscv64's SBI call with three arguments
    // and reading arm64's hcr_el2.
    // Raised by #102 (2026-12-31) on x64 from 716: monitor and mwait, with sti right before the latter so that no interrupt is lost.
    // Raised by #109 (2026-12-31) on x64 from 725: leaving the registers where the CPU that wakes from sleep finds them, and wbinvd. The way back is the
    // one of CPUs that were off and the second half of a context switch.
    // Raised by #113 (2026-12-31) on x64 from 734 and on arm64 from 739: changing page tables on the way in and out of user mode, which happens where no C#
    // is mapped, writing IBRS before the first indirect branch, filling the return stack, and the firmware's call that clears the branch predictors.
    // Raised by #105 (2026-12-31) on arm64 from 752: the keys for return addresses change where no C# may run yet or any more, and what saves a return
    // address in assembly signs it. On x64 from 809 and riscv64 from 552: the test's two functions, which do nothing there.
    // Raised by #128 (2026-12-31) on arm64 from 836: coming down from EL2 is a macro now, which the Raspberry Pi's boot shim uses too, and calling it is a line.
    // The shim's own: starting two kinds of CPU with the MMU off, and caches, tables and system registers, which C# cannot reach.
    // Raised by #120 (2027-01-01) from 812, 837 and 555: an exception's way through the registers, which C# cannot name: keeping those of the method that throws,
    // calling a catch or finally with those of its method, and going on in that method with its stack pointer; and checking arm64's signed return addresses.
    // Raised by #194 (2027-01-01) on arm64 from 911: stepping a program, which takes writes to the OS Lock and MDSCR_EL1, and keeping EL2 out of it.
    private static readonly Dictionary<string, int> Budgets = new()
    {
        ["X64"] = 864,
        ["Arm64"] = 918,
        ["RiscV64"] = 613,
        ["Common"] = 0,
        ["PiShim"] = 167,
    };

    public static TheoryData<string> Directories => ["X64", "Arm64", "RiscV64", "Common", "PiShim"];

    [Theory]
    [MemberData(nameof(Directories))]
    public void AssemblyStaysWithinItsBudget(string directory)
    {
        var count = InstructionLines(directory);
        Assert.True(count <= Budgets[directory],
            $"{directory}: {count} instruction lines of assembly, over the budget of {Budgets[directory]}. Assembly is only for what C# "
            + "cannot do (plan §21); move logic into C#, or record why it must be assembly and raise the budget with that reason.");
    }

    /// <summary>The kernel's Hal/&lt;directory&gt;/*.S and, for an architecture, the user runtime's src/User/Runtime/&lt;directory&gt;/*.S; or the boot shim's src/Boot/&lt;directory&gt;/*.S.</summary>
    public static int InstructionLines(string directory)
    {
        var root = RepositoryLayout.RepositoryRoot;
        var files = new List<string>();
        foreach (var folder in new[] { Path.Combine(root, "src", "Kernel", "Hal", directory), Path.Combine(root, "src", "User", "Runtime", directory), Path.Combine(root, "src", "Boot", directory) })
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
