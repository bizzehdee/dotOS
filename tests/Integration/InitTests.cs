using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Init, the first user process (#30): built in C# against the first user runtime, linked as a static PIE, carried in
/// the initrd and loaded by the kernel's ELF loader, it runs in user mode, prints through DebugPrint and exits; and when
/// it crashes, only Init ends (#31): this is the M6 exit criterion. Since #48 it starts the Name subsystem from the
/// initrd and stops it before it exits.
/// </summary>
public sealed class InitTests
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    public static TheoryData<string, string> ArchitecturesAndCpus => new()
    {
        { "x64", "1" }, { "arm64", "1" }, { "riscv64", "1" },
        { "x64", "4" }, { "arm64", "4" }, { "riscv64", "4" },
    };

    [Theory]
    [MemberData(nameof(ArchitecturesAndCpus))]
    public async Task InitRunsInUserModeAndExits(string arch, string cpus)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", cpus], scenario: "init");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} init did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "initrd: [0-9]+ (KiB|MiB)"), $"{arch}: no initrd.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init: process [0-9]+, loaded at 0x[0-9a-f]{16}, entry 0x[0-9a-f]{16}, stack top 0x[0-9a-f]{16}, [0-9]+ pages"),
            $"{arch}: Init was not loaded.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user init: hello from user mode"), $"{arch}: Init printed nothing.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user init: started name"), $"{arch}: Init did not start Name (#48).\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user init: name exited with status 0"), $"{arch}: Init did not stop Name cleanly.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init exited with status 0"), $"{arch}: Init did not exit cleanly.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "kernel still running after init ended"), $"{arch}: the kernel stopped.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ACrashInInitRestartsTheMachine(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "init-crash");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} init-crash did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "user init: crashing on purpose"), $"{arch}: Init did not get to its crash.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "process [0-9]+ \\(init\\) killed by a fault in thread init"),
            $"{arch}: no kill report for Init.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  access: read of 0x0{13}[0-9a-f]{3}, not mapped"),
            $"{arch}: the fault is not a read near null.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init was killed: .*"), $"{arch}: Init's end was not reported.\n{result.Transcript}");
        // Nothing supervises Init (#58): the kernel restarts the machine, which ends QEMU under -no-reboot.
        Assert.True(SerialOutput.HasLine(lines, "restarting the machine: init died"), $"{arch}: the kernel did not restart.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.ResetExitCode, $"{arch}: expected QEMU to end through the reset ({Qemu.ResetExitCode}).\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task InitIsAStaticPieWithOnlyRelativeRelocations(string arch)
    {
        var image = RepositoryLayout.InitImage(arch);
        var header = await ReadElfAsync(["-h", image]);
        var segments = await ReadElfAsync(["-l", "-W", image]);
        var relocations = await ReadElfAsync(["-r", "-W", image]);

        Assert.Contains("DYN (Shared object file)", header);
        Assert.DoesNotContain("INTERP", segments);
        foreach (var line in segments.Split('\n').Where(l => l.TrimStart().StartsWith("LOAD", StringComparison.Ordinal)))
            Assert.False(line.Contains(" RWE ", StringComparison.Ordinal), $"{arch}: a writable and executable segment:\n{line}");

        var types = relocations.Split('\n')
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f.Length >= 3 && f[2].StartsWith("R_", StringComparison.Ordinal))
            .Select(f => f[2])
            .Distinct()
            .ToList();
        Assert.NotEmpty(types);
        Assert.All(types, t => Assert.EndsWith("_RELATIVE", t, StringComparison.Ordinal));
    }

    private static async Task<string> ReadElfAsync(string[] arguments)
    {
        var result = await ExternalProcess.RunAsync("llvm-readelf", arguments, RepositoryLayout.RepositoryRoot, ToolTimeout, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.Transcript);
        return result.StandardOutput;
    }
}
