using System.Runtime.InteropServices;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The system on this machine's own CPU (KVM), which does what QEMU's emulator does not: after a sysretq an AMD CPU leaves SS
/// without the privilege bits that the kernel did not give it (#238).
/// </summary>
public sealed class HostCpuTests
{
    private const string Kvm = "/dev/kvm";

    [Fact]
    public async Task TheShellRunsOnTheHostsCpu()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !CanOpenKvm())
            Assert.Skip($"needs an x64 host and access to {Kvm}");

        _ = RepositoryLayout.KernelImage("x64");
        await using var qemu = Qemu.StartTestImage("x64", qemuArguments: ["-accel", "kvm", "-cpu", "host", "-smp", "4"], scenario: "shell", interactive: true);
        var shell = new TypedShell(qemu, "x64");
        await shell.SeeAsync("user init: the system is up");
        await shell.AskAsync("devices", " *bus:pci-host +pci");
    }

    private static bool CanOpenKvm()
    {
        try
        {
            using var file = new FileStream(Kvm, FileMode.Open, FileAccess.ReadWrite);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
