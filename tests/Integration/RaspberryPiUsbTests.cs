using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The USB controller of a Raspberry Pi (#132), QEMU's, with everything behind a hub as on the board. QEMU's hub is a full speed one, so no transaction is
/// split: tests/Analyzers does that.
/// </summary>
public sealed class RaspberryPiUsbTests
{
    private const string Prompt = "(dk> )?";
    private const string Time = Prompt + "no clock has set the time yet";          // the board has none
    private const string Bus = "usb-bus.0";
    private const string Id = "dkstick";
    private const string Label = "STICK";
    private const string FromHost = "host.bin";
    private const int Bytes = 200_001;
    private const string Mounted = $"user filesystem: \\S+ is mounted at /Volumes/usb-storage\\S+, fat32 '{Label}'";
    private const string Gone = "user storage: usb-storage\\S+ is gone.*";

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);
    private static readonly string[] HubKeyboardAndMouse =
        ["-device", $"usb-hub,bus={Bus},port=1", "-device", $"usb-kbd,bus={Bus},port=1.1", "-device", $"usb-mouse,bus={Bus},port=1.2"];

    /// <summary>As the boards are meant to be used (#129): the card starts it, and names the volume on the drive.</summary>
    [Fact]
    public async Task TheSystemRunsFromAUsbDrive()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var directory = MakeDirectory();
        try
        {
            var drive = Path.Combine(directory, "drive.img");
            var card = Path.Combine(directory, "card.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), drive);
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "pi-card.img")), card);
            var line = await SystemDisk.RunToolAsync(directory, "mtype", "-i", $"{card}@@1048576", "::/cmdline.txt");
            await RunAsync("restart", async shell =>
            {
                await shell.AskAsync("append /Home/drive.txt still here", Prompt + "appended to /Home/drive.txt");
                await shell.SeeAsync("user usb-hid: device [0-9]+: keyboard");
                await shell.SeeAsync("user device: the drivers on the disk are known");
            });
            await RunAsync("shutdown", shell => shell.AskAsync("cat /Home/drive.txt", Prompt + "still here"));

            var volume = Path.Combine(directory, "system.fat");
            await SystemDisk.ExtractAsync(drive, SystemDisk.FirstSector, SystemDisk.PeopleSectors, volume, cancellation);
            var said = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, StepTimeout, cancellation);
            Assert.True(said.ExitCode == 0 && FsckReport.Lines(said.StandardOutput, volume).Length == 0, said.Transcript);

            async Task RunAsync(string command, Func<TypedShell, Task> what)
            {
                await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, image: card, interactive: true, qemuArguments:
                [
                    "-append", line.Trim(), .. HubKeyboardAndMouse, "-drive", $"if=none,id=drive,format=raw,file={drive}", "-device", $"usb-storage,bus={Bus},port=1.3,drive=drive",
                ]);
                var shell = new TypedShell(qemu, Qemu.RaspberryPi);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync("user filesystem: usb-storage.0.p1 is mounted at /, fat32 'DOTOS'");
                await what(shell);
                await shell.AskAsync(command, "user power: (turning the machine off|restarting the machine): asked for at the shell");
                var result = await qemu.WaitAsync(StepTimeout, cancellation);
                Assert.False(result.TimedOut, result.Transcript);
                Assert.DoesNotContain("could not write everything", result.StandardOutput);
                Assert.DoesNotContain("panic: ", result.StandardOutput);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>With a network card too, and the system on the card, so that the controller's driver can be killed too.</summary>
    [Fact]
    public async Task DevicesComeAndGoAndADriverThatEndedIsStartedAgain()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var directory = MakeDirectory();
        try
        {
            var stick = Path.Combine(directory, "stick.img");
            var card = Path.Combine(directory, "card.img");
            await FatImage.MakeAsync(stick, Label, 1, cancellation);
            var source = Path.Combine(directory, FromHost);
            await File.WriteAllBytesAsync(source, FatImage.Pattern(Bytes), cancellation);
            await FatImage.RunAsync(directory, cancellation, "mcopy", "-i", $"{stick}@@{FatImage.FirstSector * FatImage.Sector}", source, "::/");
            File.Copy(RepositoryLayout.ScenarioDiskImage("shell"), card);
            var system = Regex.Match(await SystemDisk.RunToolAsync(directory, "sgdisk", "--info=1", card), "unique GUID: (\\S+)").Groups[1].Value;

            var socket = Qmp.NewSocketPath();
            await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, image: card, interactive: true, qemuArguments:
                ["-initrd", RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "arm64", "initrd-test.tar")), "-append", $"dk.test-exit dk.test-scenario=shell dk.system={system}", .. Qmp.Arguments(socket), .. HubKeyboardAndMouse,
                    "-netdev", "user,id=net0,net=10.0.11.0/24,restrict=on", "-device", $"usb-net,netdev=net0,bus={Bus},port=1.4"]);
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            var shell = new TypedShell(qemu, Qemu.RaspberryPi);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeThatKeysCountAsync();
            await UseKeyboardAndMouseAsync(1);

            // QEMU's network gives it an address by DHCP. The board's own chip is one that QEMU does not have (#134).
            await shell.SeeAsync("user usb-net: device [0-9]+: MTU 1500");
            // Until then its lines come in the middle of the question.
            await shell.SeeAsync("user device: the drivers on the disk are known");
            await qemu.WriteInputAsync("ping 10.0.11.2\r");
            await shell.AnswerAsync("May the app ping talk to the local network", "y");
            await shell.AskAsync("ping 10.0.11.2", "4 of 4 answered", 30);

            var mounts = 0;
            var at = await PlugInAsync();
            await shell.AskAsync($"cp {at}/{FromHost} {at}/copy.bin", Prompt + "copied .*", seconds: 90);
            var disk = Regex.Match(at, "^/Volumes/(.*)\\.p[0-9]+$").Groups[1].Value;
            await shell.AskAsync($"drv eject {disk}", Prompt + $"{Regex.Escape(disk)} can be taken out now", seconds: 40);
            await qmp.AskToUnplugAsync(Id, cancellation);
            var files = await FatImage.ReadAsync(stick, isClean: true, qemu.OutputSoFar, cancellation);
            Assert.Equal(FatImage.Pattern(Bytes), await File.ReadAllBytesAsync(Path.Combine(files, "copy.bin"), cancellation));

            // Its driver goes, and with it everything that is on the bus.
            at = await PlugInAsync();
            await shell.AskAsync("drv kill dwc2", "user device: dwc2 ended unexpectedly; restarting it");
            at = await SeeMountedAsync();
            await UseKeyboardAndMouseAsync(2);

            // Pulled out in the middle of a copy.
            var gone = qemu.CountLines(Gone);
            await qemu.WriteInputAsync($"cp {at}/{FromHost} {at}/torn.bin\r");
            await qmp.AskToUnplugAsync(Id, cancellation);
            await shell.SeeAsync(Gone, gone + 1);
            await shell.AskAsync("time", Time);
            at = await PlugInAsync();
            await shell.AskAsync($"ls {at}", $".* {Bytes}  {FromHost}");
            await UseKeyboardAndMouseAsync(2);
            Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
            Assert.Equal(0, qemu.CountLines("user dwc2: .*(does not work|does not stop|failed|did not start).*"));

            async Task UseKeyboardAndMouseAsync(int time)
            {
                await shell.SeeAsync("user usb-hid: device [0-9]+: keyboard", time);
                await shell.SeeAsync("user usb-hid: device [0-9]+: mouse", time);
                var (times, moves) = (qemu.CountLines(Time), qemu.CountLines("user device-tests: the pointer moved 3 -2"));
                await qmp.TypeAsync(["t", "i", "m", "e", "ret"], cancellation);
                await shell.SeeAsync(Time, times + 1);
                await qmp.MoveAsync(3, -2, cancellation);
                await shell.SeeAsync("user device-tests: the pointer moved 3 -2", moves + 1);
            }

            async Task<string> PlugInAsync()
            {
                await qmp.PlugInDiskAsync("usb-storage", Id, Bus, stick, null, IommuKind.None, cancellation, "1.3");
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

    // In the build's own directory: a system's temporary one can be in memory.
    private static string MakeDirectory() => Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-pi-{Guid.NewGuid():N}")).FullName;
}
