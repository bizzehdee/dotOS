using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The Name subsystem (#48) on every architecture with 4 CPUs. Init starts Name from the initrd with its own user-mode
/// loader, then `name-tests` with two Name capabilities of different badges. The tests register, look up and call a
/// service through the generated proxies and check who may change a name. Then Init stops Name by closing its endpoint,
/// and every process ends cleanly.
/// </summary>
public sealed class NameSubsystemTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task NamesAreRegisteredLookedUpAndGuarded(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        Assert.True(File.Exists(Path.Combine(RepositoryLayout.OutDirectory, arch, "user", "name.sig")), $"{arch}: name was not signed");
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "name");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} name did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "user init: started name"), $"{arch}: Init did not start Name.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user process: name: serving"), $"{arch}: Name did not serve.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user process: name-tests: names were registered, looked up, called, guarded and removed"),
            $"{arch}: name-tests failed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user init: name-tests exited with status 0"), $"{arch}: name-tests did not end cleanly.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user process: name: stopped"), $"{arch}: Name did not stop.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user init: name exited with status 0"), $"{arch}: Name did not end cleanly.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init exited with status 0"), $"{arch}: Init did not exit cleanly.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
