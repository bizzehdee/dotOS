using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// A USB stick (#84), QEMU's, plugged into a running system: mounted, used through the shell, ejected, and compared by the host. Then the ways in
/// which it should not go: its driver, or the bus's, is killed, and it is pulled out while it is in use. A USB keyboard and mouse are there all the
/// time, and work at the end as at the beginning.
/// </summary>
public sealed class UsbStorageTests
{
    private const string Label = "STICK";
    private const string FromHost = "host.bin";
    private const int Bytes = 1_000_001;
    private const string Prompt = "(dk> )?";
    private const string Utc = Prompt + "20[0-9][0-9]-.* UTC.*";
    private const string Bus = "dkusb.0";
    private const string Id = "dkstick";
    private const string Started = "user device: started usb-storage 0.1.0";
    private const string Mounted = $"user filesystem: \\S+ is mounted at /Volumes/usb-storage\\S+, fat32 '{Label}'";
    private const string Gone = "user storage: usb-storage\\S+ is gone.*";
    private const string Asleep = "user xhci: device [0-9]+: port 1: sleeps while nothing uses it";
    private const string Killed = "user device: usb-storage ended unexpectedly; restarting it";

    public static TheoryData<string, IommuKind> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task AStickIsUsedEjectedAndPulledOut(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-stick-{Guid.NewGuid():N}")).FullName;
        try
        {
            var stick = Path.Combine(directory, "stick.img");
            await FatImage.MakeAsync(stick, Label, 1, cancellation);
            var source = Path.Combine(directory, FromHost);
            await File.WriteAllBytesAsync(source, FatImage.Pattern(Bytes), cancellation);
            await FatImage.RunAsync(directory, cancellation, "mcopy", "-i", $"{stick}@@{FatImage.FirstSector * FatImage.Sector}", source, "::/");

            var socket = Qmp.NewSocketPath();
            string[] machine = arch == "x64" ? ["-machine", "i8042=off"] : [];
            await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, iommu: iommu,
                qemuArguments: [.. machine, .. Qmp.Arguments(socket), "-device", "qemu-xhci,id=dkusb", "-device", $"usb-hub,bus={Bus},port=4",
                    "-device", $"usb-kbd,bus={Bus},port=3", "-device", $"usb-mouse,bus={Bus},port=4.1"]);
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user device: indexed usb-storage 0.1.0");
            Assert.Equal(0, qemu.CountLines(Started));

            // At USB 3 speed, and at full speed behind a hub. What was ejected is all there, and the volume is clean.
            var mounts = 0;
            await shell.SeeThatKeysCountAsync();
            await UseKeyboardAndMouseAsync(1);
            foreach (var port in (string[])["1", "4.3"])
            {
                var at = await PlugInAsync(port);
                Assert.Equal(1, qemu.CountLines(Started));
                await shell.AskAsync($"ls {at}", $".* {Bytes}  {FromHost}");
                await shell.AskAsync($"cp {at}/{FromHost} {at}/copy{port}.bin", Prompt + "(copied .*|.*copy. is there already)", seconds: 60);
                await shell.AskAsync($"append {at}/notes.txt port {port}", Prompt + "appended to .*/notes.txt");
                // On the controller's own port it goes to sleep (#234), and is there when it is wanted; its driver notices nothing.
                if (port == "1")
                {
                    await shell.SeeAsync(Asleep);
                    await shell.AskAsync($"append {at}/notes.txt awake again", Prompt + "appended to .*/notes.txt");
                    await shell.AskAsync($"cat {at}/notes.txt", Prompt + "awake again");
                }

                var disk = Regex.Match(at, "^/Volumes/(.*)\\.p[0-9]+$").Groups[1].Value;
                await shell.AskAsync($"drv eject {disk}", Prompt + $"{Regex.Escape(disk)} can be taken out now", seconds: 40);
                await qmp.AskToUnplugAsync(Id, cancellation);
                var files = await FatImage.ReadAsync(stick, isClean: true, $"{arch}:\n{qemu.OutputSoFar}", cancellation);
                Assert.Equal(FatImage.Pattern(Bytes), await File.ReadAllBytesAsync(Path.Combine(files, $"copy{port}.bin"), cancellation));
            }

            // Both drivers are replaced under it, and it is mounted again.
            var used = await PlugInAsync("2");
            await shell.AskAsync($"append {used}/killed.txt before", Prompt + "appended to .*/killed.txt");
            await shell.AskAsync("drv kill usb-storage", Killed);
            used = await SeeMountedAsync();
            await shell.AskAsync($"append {used}/killed.txt after one", Prompt + "appended to .*/killed.txt");
            await shell.AskAsync("drv kill xhci", "user device: xhci ended unexpectedly; restarting it");
            used = await SeeMountedAsync();
            await shell.AskAsync($"append {used}/killed.txt after both", Prompt + "appended to .*/killed.txt");
            await shell.AskAsync($"cat {used}/killed.txt", Prompt + "after one");

            // Pulled out in the middle of a copy: that fails, the system goes on, and the next time it works.
            await qemu.WriteInputAsync($"cp {used}/{FromHost} {used}/torn.bin\r");
            var gone = qemu.CountLines(Gone);
            await qmp.AskToUnplugAsync(Id, cancellation);
            await shell.SeeAsync(Gone, gone + 1);
            await shell.AskAsync("time", Utc);
            used = await PlugInAsync("1");
            await shell.AskAsync($"ls {used}", $".* {Bytes}  {FromHost}");
            await UseKeyboardAndMouseAsync(2);

            Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
            Iommu.AssertQuiet(arch, iommu, qemu.OutputSoFar, until: Killed);

            async Task UseKeyboardAndMouseAsync(int time)
            {
                // Again after xhci was killed.
                await shell.SeeAsync("user usb-hid: device [0-9]+: keyboard", time);
                await shell.SeeAsync("user usb-hid: device [0-9]+: mouse", time);
                var before = qemu.CountLines(Utc);
                await qmp.TypeAsync(["t", "i", "m", "e", "ret"], cancellation);
                await shell.SeeAsync(Utc, before + 1);
                await qmp.MoveAsync(3, -2, cancellation);
                await shell.SeeAsync("user device-tests: the pointer moved 3 -2", time);
            }

            async Task<string> PlugInAsync(string port)
            {
                await qmp.PlugInDiskAsync("usb-storage", Id, Bus, stick, null, iommu, cancellation, port);
                return await SeeMountedAsync();
            }

            async Task<string> SeeMountedAsync()
            {
                await shell.SeeAsync(Mounted, ++mounts);
                return Regex.Matches(qemu.OutputSoFar, $"is mounted at (/Volumes/usb-storage\\S+), fat32 '{Label}'")[^1].Groups[1].Value;
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
