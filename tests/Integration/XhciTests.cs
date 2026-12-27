using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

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

    public static TheoryData<string, bool> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task DevicesAreFoundAsTheyComeAndGo(string arch, bool iommu)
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

    private static string Found(string what) => $"user xhci: device [0-9]+: port [0-9]+: {what}";
}
