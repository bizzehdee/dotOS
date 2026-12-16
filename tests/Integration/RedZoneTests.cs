using DotKernel.Tests.Integration.Infrastructure;
using DotKernel.Tests.Integration.X64;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// ILC's x64 code never uses the System V red zone, so an interrupt taken in kernel mode cannot overwrite
/// live data below %rsp (plan section 20). Checked on the kernel and on the runtime helper probe, whose
/// features exercise far more code generation.
/// </summary>
public sealed class RedZoneTests
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    [Theory]
    // llvm-objdump labels a function with an export alias by that alias, not by its mangled name.
    [InlineData("obj/kernel.o", "kmain")]
    [InlineData("probe/probe.o", "probe_stackalloc")]
    public async Task IlcX64CodeDoesNotUseTheRedZone(string objectPath, string functionThatMustBeRead)
    {
        var path = RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "x64", objectPath));

        var report = RedZoneChecker.Check(await DisassembleAsync(path, TestContext.Current.CancellationToken));

        Assert.Contains(functionThatMustBeRead, report.Functions);
        Assert.True(report.Findings.Count == 0,
            $"{objectPath} touches memory below %rsp:\n" + string.Join("\n", report.Findings.Select(f => $"  {f.Function}: {f.Instruction} ({f.Reason})")));
    }

    [Fact]
    public async Task TheCheckReportsCodeThatUsesTheRedZone()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("dotkernel-redzone-");
        try
        {
            var source = Path.Combine(directory.FullName, "redzone.S");
            var objectFile = Path.Combine(directory.FullName, "redzone.o");
            await File.WriteAllTextAsync(source, """
                    .text
                    .globl below_rsp
                below_rsp:                  # a leaf storing into the red zone
                    movq %rdi, -8(%rsp)
                    movq -8(%rsp), %rax
                    retq
                    .globl below_frame
                below_frame:                # %rbp-relative, under the 8 bytes the prologue pushed
                    pushq %rbp
                    movq %rsp, %rbp
                    movq %rdi, -16(%rbp)
                    popq %rbp
                    retq
                    .globl unknown_stack_change
                unknown_stack_change:       # a %rsp update the check does not know
                    andq $-16, %rsp
                    retq
                """, cancellationToken);
            var assemble = await ExternalProcess.RunAsync("clang",
                ["--target=x86_64-unknown-elf", "-c", "-o", objectFile, source], directory.FullName, ToolTimeout, cancellationToken);
            Assert.True(assemble.ExitCode == 0, assemble.Transcript);

            var report = RedZoneChecker.Check(await DisassembleAsync(objectFile, cancellationToken));

            Assert.Equal(
                ["below_frame", "below_rsp", "unknown_stack_change"],
                report.Findings.Select(finding => finding.Function).Distinct().Order(StringComparer.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<string> DisassembleAsync(string objectFile, CancellationToken cancellationToken)
    {
        var result = await ExternalProcess.RunAsync("llvm-objdump",
            ["-d", "--no-show-raw-insn", "--x86-asm-syntax=att", objectFile], RepositoryLayout.RepositoryRoot, ToolTimeout, cancellationToken);
        Assert.True(result.ExitCode == 0, result.Transcript);
        return result.StandardOutput;
    }
}
