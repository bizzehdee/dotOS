namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>Boots the built test image through build/run.sh, which finds the firmware and sets QEMU up.</summary>
public static class Qemu
{
    /// <summary>The status QEMU exits with when the kernel ends it after a successful test boot (every architecture).</summary>
    public const int SuccessExitCode = 33;

    /// <summary>The status QEMU exits with when the kernel stops a test boot on a failure (every architecture).</summary>
    public const int FailureExitCode = 35;

    /// <summary>
    /// The status QEMU exits with when the guest resets the machine (#58): run.sh passes <c>-no-reboot</c>, so a reset ends
    /// QEMU as a clean shutdown would.
    /// </summary>
    public const int ResetExitCode = 0;

    /// <summary>In place of an architecture: arm64 on a Raspberry Pi 3B, from our own boot shim (#128). It has four CPUs and 1 GiB, and an image is the card in its slot (#133).</summary>
    public const string RaspberryPi = "raspi3b";

    public static readonly TimeSpan BootTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Boots out/disk-test.img for <paramref name="arch"/>, or out/disk-test-<paramref name="scenario"/>.img
    /// when a scenario is given. With a port, QEMU waits for GDB on 127.0.0.1:port.
    /// <paramref name="qemuArguments"/> go to QEMU after run.sh's own; a later <c>-cpu</c> replaces run.sh's.
    /// With <paramref name="interactive"/>, standard input stays open: what the test writes to it reaches
    /// the guest's serial port. With a <paramref name="deployPort"/> the machine takes packages on 127.0.0.1:port, with a <paramref name="debugPort"/> GDB; the machine has the two devices in the order of <paramref name="debugFirst"/>. An <paramref name="image"/> is booted instead of a built one, and keeps what the guest writes.
    /// </summary>
    public static ExternalProcess StartTestImage(
        string arch, int? gdbPort = null, IEnumerable<string>? qemuArguments = null, string? scenario = null,
        bool interactive = false, string? image = null, int? deployPort = null, int? debugPort = null, bool debugFirst = false, IommuKind iommu = IommuKind.None, bool secureBoot = false)
    {
        List<string> arguments = [RepositoryLayout.RunScript, "--arch", arch];
        if (arch == RaspberryPi)
        {
            // No disk image: out/arm64/kernel8.img, with the same command line.
            _ = RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "arm64", "kernel8.img"));
            arguments = [RepositoryLayout.RunScript, "--arch", "arm64", "--machine", "raspi3b"];
            // One to type at stays up, as with an image.
            if (image is not null)
                arguments.AddRange(["--image", image]);
            else if (scenario is not null || !interactive)
                arguments.AddRange(scenario is null ? ["--test"] : ["--scenario", scenario]);
        }
        else if (image is not null)
        {
            arguments.AddRange(["--image", image]);
        }
        else if (scenario is null)
        {
            _ = RepositoryLayout.TestDiskImage;
            arguments.Add("--test");
        }
        else
        {
            _ = RepositoryLayout.ScenarioDiskImage(scenario);
            arguments.AddRange(["--scenario", scenario]);
        }

        if (iommu != IommuKind.None)
            arguments.Add(iommu == IommuKind.Amd ? "--amd-iommu" : "--iommu");
        if (secureBoot)
            arguments.Add("--secure-boot");
        if (gdbPort is { } port)
            arguments.AddRange(["--gdb-port", port.ToString()]);
        string[] deployLine = deployPort is { } deploy ? ["--deploy-port", deploy.ToString()] : [];
        string[] debugLine = debugPort is { } debug ? ["--debug-port", debug.ToString()] : [];
        arguments.AddRange(debugFirst ? [.. debugLine, .. deployLine] : [.. deployLine, .. debugLine]);
        if (qemuArguments is not null)
            arguments.AddRange(["--", .. qemuArguments]);
        // Through bash, so the script runs on any host that has one (plan section 4).
        return ExternalProcess.Start("bash", arguments, RepositoryLayout.RepositoryRoot, keepStandardInputOpen: interactive);
    }
}
