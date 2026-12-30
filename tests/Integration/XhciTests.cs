using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The xHCI driver (#81) with QEMU's controller: what is plugged in from the start, what comes and goes, and a driver that is killed. Its log
/// says what it found.
/// </summary>
public sealed class XhciTests
{
    private const int Replugs = 10;
    private const string Bus = "dkusb.0";
    private const string Keyboard = "0627:0001, high speed";
    private const string Mouse = "0627:0001, full speed";
    private const string Stick = "46f4:0001, super speed";

    public static TheoryData<string, IommuKind> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task DevicesAreFoundAsTheyComeAndGo(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, iommu: iommu, qemuArguments:
        [
            .. Qmp.Arguments(socket), "-device", "qemu-xhci,id=dkusb", "-device", $"usb-kbd,bus={Bus}",
            "-blockdev", "driver=null-co,node-name=dkstick,size=1048576,read-zeroes=on", "-device", $"usb-storage,bus={Bus},drive=dkstick",
        ]);
        await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user device: started xhci 0.1.0");
        await shell.SeeAsync(Found(Keyboard));
        await shell.SeeAsync(Found(Stick));

        for (var i = 1; i <= Replugs; i++)
        {
            await qmp.PlugInUsbAsync("usb-mouse", "dkmouse", Bus, isFullSpeed: true, cancellation);
            await shell.SeeAsync(Found(Mouse), i);
            await qmp.AskToUnplugAsync("dkmouse", cancellation);
            await shell.SeeAsync("user xhci: device [0-9]+: port [0-9]+: the device is gone", i);
        }

        const string Killed = "user device: xhci ended unexpectedly; restarting it";
        await shell.AskAsync("drv kill xhci", Killed);
        // Again perhaps, when the answer was not seen in time: then it found them more than twice.
        await shell.SeeAsync(Found(Keyboard), 2);
        await shell.SeeAsync(Found(Stick), 2);
        Assert.Equal(Replugs, qemu.CountLines(Found(Mouse)));
        Assert.Equal(0, qemu.CountLines("user xhci: device [0-9]+: .*(does not work|failed|did not start).*"));
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
        Iommu.AssertQuiet(arch, iommu, qemu.OutputSoFar, until: Killed);
    }

    /// <summary>
    /// A keyboard behind a hub (#82): the hub's driver comes from the disk only once there is a hub, and what is behind it goes and comes
    /// with the keyboard, the hub, and each of the two drivers.
    /// </summary>
    [Theory]
    [MemberData(nameof(Machines))]
    public async Task AKeyboardBehindAHubComesAndGoes(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, iommu: iommu,
            qemuArguments: [.. Qmp.Arguments(socket), "-device", "qemu-xhci,id=dkusb"]);
        await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user xhci: device [0-9]+: 8 ports");
        await shell.SeeAsync("user device: indexed usb-hub 0.1.0 from the disk");
        Assert.Equal(0, qemu.CountLines("user device: started usb-hub .*"));

        // QEMU's second USB 2 port is the controller's sixth.
        const string Behind = "user xhci: device [0-9]+: port 6.3: ";
        const string Hub = "user xhci: device [0-9]+: port 6: ";
        const string HubWorks = "user usb-hub: device [0-9]+: 8 ports";
        await qmp.PlugInUsbAtAsync("usb-hub", "dkhub", Bus, "2", cancellation);
        await shell.SeeAsync(Hub + "0409:55aa, full speed");
        await shell.SeeAsync("user device: started usb-hub 0.1.0");
        await shell.SeeAsync(HubWorks);
        for (var i = 1; i <= Replugs; i++)
        {
            await qmp.PlugInUsbAtAsync("usb-kbd", "dkkeys", Bus, "2.3", cancellation);
            await shell.SeeAsync(Behind + Mouse, i);
            if (i == Replugs)
                break;
            await qmp.AskToUnplugAsync("dkkeys", cancellation);
            await shell.SeeAsync(Behind + "the device is gone", i);
        }

        var found = Replugs;
        const string HubKilled = "user device: usb-hub ended unexpectedly; restarting it";
        await shell.AskAsync("drv kill usb-hub", HubKilled);
        await shell.SeeAsync(HubWorks, 2);
        await shell.SeeAsync(Behind + Mouse, ++found);

        await shell.AskAsync("drv kill xhci", "user device: xhci ended unexpectedly; restarting it");
        await shell.SeeAsync(HubWorks, 3);
        await shell.SeeAsync(Behind + Mouse, ++found);

        await qmp.AskToUnplugAsync("dkhub", cancellation);
        await shell.SeeAsync(Hub + "the device is gone");
        await qmp.PlugInUsbAtAsync("usb-hub", "dkhub", Bus, "2", cancellation);
        await shell.SeeAsync(HubWorks, 4);
        await qmp.PlugInUsbAtAsync("usb-kbd", "dkkeys", Bus, "2.3", cancellation);
        await shell.SeeAsync(Behind + Mouse, ++found);
        Assert.Equal(0, qemu.CountLines("user (xhci|usb-hub): device [0-9]+: .*(does not work|failed|did not start|gets no power|could not).*"));
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
        Iommu.AssertQuiet(arch, iommu, qemu.OutputSoFar, until: HubKilled);
    }

    private static string Found(string what) => $"user xhci: device [0-9]+: port [0-9]+: {what}";
}
