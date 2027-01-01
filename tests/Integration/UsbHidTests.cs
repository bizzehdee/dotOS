using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// USB keyboards and mice (#83) with QEMU's, plugged into a running system. What is typed has to reach the shell, and what the mouse does the
/// log. x64 has no PS/2 controller here, so that all of it came through <c>usb-hid</c>.
/// </summary>
public sealed class UsbHidTests
{
    private const int Replugs = 5;
    private const string Bus = "dkusb.0";
    private const string Utc = "(dk> )?20[0-9][0-9]-[01][0-9]-[0-3][0-9] [0-2][0-9]:[0-5][0-9]:[0-5][0-9] UTC.*";
    private const string Keyboard = "user usb-hid: device [0-9]+: keyboard";
    private const string Mouse = "user usb-hid: device [0-9]+: mouse";
    private const string Started = "user device: started usb-hid 0.1.0";
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(10);

    public static TheoryData<string, IommuKind> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task KeysAndMouseWorkHoweverTheyComeAndGo(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        string[] machine = arch == "x64" ? ["-machine", "i8042=off"] : [];
        await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, iommu: iommu,
            qemuArguments: [.. machine, .. Qmp.Arguments(socket), "-device", "qemu-xhci,id=dkusb"]);
        await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        // Not every machine here has a screen.
        if (qemu.OutputSoFar.Contains("user init: started display", StringComparison.Ordinal))
            await shell.SeeAsync(PersonAtScreen.KnowsTheLock);
        await shell.SeeAsync("user xhci: device [0-9]+: 8 ports");
        await shell.SeeAsync("user device: indexed usb-hid 0.1.0 from the disk");
        await shell.SeeThatKeysCountAsync();
        Assert.Equal(0, qemu.CountLines(Started));

        for (var i = 1; i <= Replugs; i++)
        {
            await qmp.PlugInUsbAtAsync("usb-kbd", "dkkeys", Bus, "1", cancellation);
            await shell.SeeAsync(Keyboard, i);
            await TypeAsync();
            await qmp.AskToUnplugAsync("dkkeys", cancellation);
            await shell.SeeAsync("user xhci: device [0-9]+: port 5: the device is gone", i);
        }

        await qmp.PlugInUsbAtAsync("usb-mouse", "dkmouse", Bus, "3", cancellation);
        await shell.SeeAsync(Mouse);
        await UseMouseAsync(1);

        // Behind a hub, and with everything that is in between started anew.
        await qmp.PlugInUsbAtAsync("usb-hub", "dkhub", Bus, "2", cancellation);
        await shell.SeeAsync("user usb-hub: device [0-9]+: 8 ports");
        await qmp.PlugInUsbAtAsync("usb-kbd", "dkkeys", Bus, "2.3", cancellation);
        var keyboards = Replugs + 1;
        await shell.SeeAsync(Keyboard, keyboards);
        await TypeAsync();
        Assert.Equal(1, qemu.CountLines(Started));
        const string Killed = "user device: usb-hid ended unexpectedly; restarting it";
        await shell.AskAsync("drv kill usb-hid", Killed);
        await shell.SeeAsync(Keyboard, ++keyboards);
        await shell.SeeAsync(Mouse, 2);
        await TypeAsync();
        await UseMouseAsync(2);
        await shell.AskAsync("drv kill xhci", "user device: xhci ended unexpectedly; restarting it");
        await shell.SeeAsync(Keyboard, ++keyboards);
        await shell.SeeAsync(Mouse, 3);
        await TypeAsync();
        await UseMouseAsync(3);

        Assert.Equal(0, qemu.CountLines("user (xhci|usb-hub|usb-hid): device [0-9]+: .*(does not work|failed|cannot be read|neither|do not arrive|boot protocol).*"));
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
        Iommu.AssertQuiet(arch, iommu, qemu.OutputSoFar, until: Killed);

        async Task TypeAsync()
        {
            var before = qemu.CountLines(Utc);
            await qmp.TypeAsync(["t", "i", "m", "e", "ret"], cancellation);
            Assert.True(await qemu.WaitForLinesAsync(Utc, before + 1, AnswerTimeout, cancellation), $"{arch}: the USB keyboard did not reach the shell.\n{qemu.OutputSoFar}");
        }

        async Task UseMouseAsync(int time)
        {
            await qmp.MoveAsync(3, -2, cancellation);
            await qmp.ClickAsync("left", cancellation);
            await qmp.ClickAsync("wheel-down", cancellation);
            await shell.SeeAsync("user device-tests: the pointer moved 3 -2", time);
            await shell.SeeAsync("user device-tests: the pointer button 0 down", time);
            await shell.SeeAsync("user device-tests: the pointer button 0 up", time);
            await shell.SeeAsync("user device-tests: the pointer wheel 0 1", time);
        }
    }
}
