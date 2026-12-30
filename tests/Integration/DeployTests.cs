using System.Net;
using System.Net.Sockets;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// <c>dk deploy</c> (#78) into a running machine: nothing is installed before the owner said yes at the trusted prompt, then any version is, but
/// only one that the build key signed; and after a no, nothing until the machine restarts.
/// </summary>
public sealed class DeployTests
{
    private const string App = "package-app";
    internal const string Question = "Let a computer on this machine's debug port install and replace apps and drivers until it restarts?";
    private const string Asking = "waiting for the owner's answer at the machine";
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(4);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ADeveloperDeploysOnceTheOwnerAllowsIt(string arch)
    {
        var (qemu, port) = Start(arch);
        await using var running = qemu;
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user deploy: listening on virtio-console.0");
        // Until then a line for each driver comes, which could be in the middle of the question.
        await shell.SeeAsync("user device: the drivers on the disk are known");
        await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");

        var asked = new TaskCompletionSource();
        var first = DeployAsync(port, "package-app-1.1.0.dkpkg", asked);
        await Task.WhenAny(asked.Task, first);
        // Longer than a machine waits for a sender that says nothing.
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Assert.False(first.IsCompleted, qemu.OutputSoFar);
        Assert.DoesNotContain("deployed", qemu.OutputSoFar);
        // The first Enter settles it.
        await qemu.WriteInputAsync("y\r");
        Assert.Equal((true, "installed package-app 1.1.0"), await first);
        await shell.AskAsync("run " + App, $"user {App}: version 1.1.0 with '' after 0 runs");

        // An older one and the same again, without another question.
        Assert.Equal((true, "installed package-app 1.0.0"), await DeployAsync(port, "package-app-1.0.0.dkpkg"));
        Assert.Equal((true, "installed package-app 1.0.0"), await DeployAsync(port, "package-app-1.0.0.dkpkg"));
        await shell.AskAsync("run " + App, $"user {App}: version 1.0.0 with '' after [1-9][0-9]* runs");
        // A driver (#80) is used at once.
        Assert.Equal((true, "installed acpi-battery 0.2.0"), await DeployAsync(port, "acpi-battery-0.2.0.dkpkg"));
        await shell.AskAsync("drv list", "(dk> )?acpi-battery 0.2.0 stopped");
        var (isInstalled, why) = await DeployAsync(port, "another-key.dkpkg");
        Assert.False(isInstalled);
        Assert.StartsWith("not installed: it is signed with another key", why, StringComparison.Ordinal);
        Assert.True(qemu.OutputSoFar.Split(Question).Length == 2, $"{arch}: the owner was not asked once.\n{qemu.OutputSoFar}");
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task NothingIsDeployedWithoutTheOwner(string arch)
    {
        var (qemu, port) = Start(arch);
        await using var running = qemu;
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user deploy: listening on virtio-console.0");
        // Until then a line for each driver comes, which could be in the middle of the question.
        await shell.SeeAsync("user device: the drivers on the disk are known");
        var asked = new TaskCompletionSource();
        var first = DeployAsync(port, "package-app-1.0.0.dkpkg", asked);
        await Task.WhenAny(asked.Task, first);
        Assert.False(first.IsCompleted, qemu.OutputSoFar);
        await qemu.WriteInputAsync("n\r");
        Assert.Equal((false, "not installed: the owner did not allow it"), await first);
        Assert.Equal((false, "not installed: the owner did not allow it"), await DeployAsync(port, "package-app-1.0.0.dkpkg"));
        await shell.AskAsync("pkg list", "(dk> )?no app is installed");
        Assert.True(qemu.OutputSoFar.Split(Question).Length == 2, $"{arch}: the owner was not asked once.\n{qemu.OutputSoFar}");
    }

    internal static (ExternalProcess Qemu, int Port) Start(string arch, params string[] qemuArguments) => Start(arch, "shell", qemuArguments);

    internal static (ExternalProcess Qemu, int Port) Start(string arch, string scenario, string[] qemuArguments)
    {
        _ = RepositoryLayout.KernelImage(arch);
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }

        return (Qemu.StartTestImage(arch, qemuArguments: qemuArguments, scenario: scenario, interactive: true, deployPort: port), port);
    }

    internal static async Task<(bool IsInstalled, string Last)> DeployAsync(int port, string package, TaskCompletionSource? asked = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Limit);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(RepositoryLayout.OutDirectory, "app-packages", package), limit.Token);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, limit.Token);
        await using var machine = client.GetStream();
        var last = "";
        var isInstalled = await Deployer.DeployAsync(machine, bytes, said =>
        {
            last = said;
            if (said == Asking)
                asked?.TrySetResult();
        }, limit.Token);
        return (isInstalled, last);
    }
}
