using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary><c>dk run</c> (#199) as a person starts it: a machine with every device it knows, and one whose disk keeps what the system writes.</summary>
public sealed class DkRunTests
{
    private const int EmptyDiskBlocks = 64 * 1024 * 1024 / 512;
    private static readonly string Dk = Path.Combine(RepositoryLayout.RepositoryRoot, "tools", "Dk", "bin", "Release", "net11.0", "dk.dll");

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EachDeviceGetsItsDriver(string arch)
    {
        await using var machine = Start("--arch", arch, "--devices", "nvme,sata,virtio-blk,usb-disk,virtio-net,e1000e,usb-net,usb-kbd,usb-mouse,usb-hub,edu");
        var shell = new TypedShell(machine, arch);
        foreach (var driver in (string[])["nvme", "ahci", "virtio-blk", "usb-storage", "virtio-net", "e1000e", "usb-net", "usb-hid", "usb-hub"])
            await shell.SeeAsync($"user device: started {driver} .*");
        // That one is for whoever writes a driver: the tests' own is not in an ordinary image (#265).
        await shell.SeeAsync("user device: no driver for node [0-9]+ \\(pci:1234:11e8\\)");
        foreach (var disk in (string[])["nvme", "ahci", "virtio-blk", "usb-storage"])
            await shell.SeeAsync($"user {disk}: device [0-9]+: {EmptyDiskBlocks} blocks of 512 bytes.*");
        await shell.SeeAsync("user usb-hid: device [0-9]+: keyboard");
        await shell.SeeAsync("user usb-hid: device [0-9]+: mouse");
        Assert.DoesNotContain("panic: ", machine.OutputSoFar);
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AKeptDiskStillHasADeployedAppAfterARestart(string arch)
    {
        const string App = "package-app";
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-dk-run-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "my.img");
            var port = DebugTests.FreeLoopbackPort();
            string[] options = ["--arch", arch, "--disk", disk, "--deploy-port", port.ToString()];
            await using (var machine = Start(options))
            {
                var shell = await UpAsync(machine, arch);
                var second = await Start("--arch", arch, "--disk", disk).WaitAsync(TimeSpan.FromSeconds(30), token);
                Assert.Equal(2, second.ExitCode);
                Assert.Contains("another run may have open", second.StandardError, StringComparison.Ordinal);

                await shell.SeeAsync("user deploy: listening on dotos.deploy");
                var asked = new TaskCompletionSource();
                var deployed = DeployTests.DeployAsync(port, "package-app-1.0.0.dkpkg", asked);
                await Task.WhenAny(asked.Task, deployed);
                // For its first second a question takes no answer.
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                await machine.WriteInputAsync("y\r");
                Assert.Equal((true, $"installed {App} 1.0.0"), await deployed);
                await machine.WriteInputAsync("shutdown\r");
                var end = await machine.WaitAsync(Qemu.BootTimeout, token);
                Assert.False(end.TimedOut, end.Transcript);
            }

            await using var again = Start(options);
            await (await UpAsync(again, arch)).AskAsync($"run {App}", $"user {App}: version 1.0.0.*");
            Assert.DoesNotContain("panic: ", again.OutputSoFar);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<TypedShell> UpAsync(ExternalProcess machine, string arch)
    {
        var shell = new TypedShell(machine, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user device: the drivers on the disk are known");
        await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
        await shell.SeeThatKeysCountAsync();
        return shell;
    }

    private static ExternalProcess Start(params string[] options) => ExternalProcess.Start("dotnet", [Dk, "--root", RepositoryLayout.RepositoryRoot, "run", .. options],
        RepositoryLayout.RepositoryRoot, keepStandardInputOpen: true);
}
