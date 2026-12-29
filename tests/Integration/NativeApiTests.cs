using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// M8's exit criterion (#49) on every architecture with 4 CPUs: Init starts Name and ApiNative, and a sample app started
/// through ApiNative registers a service with Name and calls it through the generated proxy. Every user image carries the
/// note naming its API subsystem, and ApiNative refuses what is not a native program.
/// </summary>
public sealed class NativeApiTests
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AnAppStartedThroughApiNativeCallsAServiceItFoundThroughName(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "init");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} init did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        foreach (var expected in new[]
        {
            "user init: started name",
            "user init: started api-native",
            "user api-native: serving",
            "user init: started greeter-app through api-native",
            "user greeter-app: hello, greeter-app, from sample.greeter through Name and a generated proxy",
            "user init: greeter-app exited with status 0",
            "user init: api-native exited with status 0",
            "user init: name exited with status 0",
            "init exited with status 0",
        })
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ApiNativeRefusesWhatIsNotANativeProgram(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "name");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} name did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user init: api-native refused a member that is not a program and one that is missing"),
            $"{arch}: ApiNative started something it should refuse.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EveryUserImageNamesTheNativeSubsystem(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        // The programs the initrd carries: its members without an extension (the rest are signatures and the public key), except the list of authorities (#93).
        var images = new List<string>();
        await using (var initrd = File.OpenRead(Path.Combine(RepositoryLayout.OutDirectory, arch, "initrd.tar")))
        {
            var reader = new System.Formats.Tar.TarReader(initrd);
            while (await reader.GetNextEntryAsync(cancellationToken: TestContext.Current.CancellationToken) is { } entry)
            {
                if (Path.GetExtension(entry.Name).Length == 0 && entry.Name != "trusted-roots")
                    images.Add(Path.Combine(RepositoryLayout.OutDirectory, arch, "user", entry.Name));
            }
        }

        Assert.Contains(images, f => Path.GetFileName(f) == "greeter-app");
        foreach (var image in images)
        {
            var notes = await ExternalProcess.RunAsync("llvm-readelf", ["-n", image], RepositoryLayout.RepositoryRoot, ToolTimeout, TestContext.Current.CancellationToken);
            Assert.True(notes.ExitCode == 0, notes.Transcript);

            // Owner "DotKernel", then the descriptor "native" and its terminator.
            Assert.Contains("DotKernel", notes.StandardOutput);
            Assert.Contains("6e 61 74 69 76 65 00", notes.StandardOutput);
        }
    }
}
