using System.Text;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>Suspending to memory (#109) on x64, the only machine of QEMU's that can. The test wakes it over QMP.</summary>
public sealed class SleepTests
{
    private const int Rounds = 10;
    private const int Sleeps = 3;
    private static readonly string[] Suspendable = ["-global", "ICH9-LPC.disable_s3=0"];

    /// <summary>SleepScenarios: clock, timers, IPIs and the other CPUs work after each time.</summary>
    [Theory]
    [InlineData(1, IommuKind.None)]
    [InlineData(4, IommuKind.None)]
    [InlineData(4, IommuKind.Usual)]
    [InlineData(4, IommuKind.Amd)]
    public async Task TheKernelSleepsAndWakes(int cpus, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage("x64", scenario: "sleep", iommu: iommu, qemuArguments: [.. Suspendable, "-smp", $"{cpus}", .. Qmp.Arguments(socket)]);
        await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
        for (var i = 0; i < Rounds; i++)
            await qmp.WakeWhenAsleepAsync(Qemu.BootTimeout, cancellation);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
        Assert.False(result.TimedOut, result.Transcript);
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.Equal(Rounds, lines.Count(line => line == "sleep: awake"));
        Assert.True(SerialOutput.HasLine(lines, $"sleep: threads that ran after it: {Rounds * cpus}"), result.Transcript);
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, result.Transcript);
    }

    /// <summary>
    /// The whole system, on the image that people start: an app that writes to its file all the time knows nothing of the sleeps, and the volume is in order
    /// at the end.
    /// </summary>
    [Fact]
    public Task AnAppGoesOnWritingAcrossSleeps() =>
        PowerTests.StopAsync("x64", Suspendable, "guest-shutdown", async (qemu, shell, qmp) =>
        {
            await shell.AskAsync("run closing-app polite", "user closing-app: polite works", 60);
            for (var i = 1; i <= Sleeps; i++)
            {
                await qemu.WriteInputAsync("power suspend\r");
                try
                {
                    await qmp.WakeWhenAsleepAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Assert.Fail($"The machine did not fall asleep the {i}. time.\n{qemu.OutputSoFar}");
                }

                await shell.SeeAsync("(dk> )?the machine is awake again", i);
            }

            Assert.Equal(0, qemu.CountLines(".*(cannot go on after a sleep|starting it again|killed by a fault|is gone|cannot be suspended|did not come back|does not answer).*"));
            await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
        }, (log, work) =>
        {
            Assert.Contains("user closing-app: polite finished", log);
            Assert.EndsWith("working\nfinished\n", work);
        });

    /// <summary>
    /// Each kind of disk is written to after each sleep, under the mount it had before; the keyboard types on. A stick that was swapped for one of its kind
    /// while the machine slept is another volume, and nothing meant for the first reaches it.
    /// </summary>
    [Theory]
    [InlineData(IommuKind.None)]
    [InlineData(IommuKind.Usual)]
    [InlineData(IommuKind.Amd)]
    public async Task DisksAndUsbDevicesGoOnAcrossSleeps(IommuKind iommu)
    {
        const string Utc = "(dk> )?20[0-9][0-9]-.* UTC.*";
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-sleep-{Guid.NewGuid():N}")).FullName;
        try
        {
            string[] labels = ["NVME", "SATA", "STICK", "CARD"];
            foreach (var label in (string[])[.. labels, "OTHER"])
                await FatImage.MakeAsync(ImageOf(label), label, 1, cancellation);
            var socket = Qmp.NewSocketPath();
            var system = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), system);
            await using var qemu = Qemu.StartTestImage("x64", image: system, interactive: true, iommu: iommu, qemuArguments:
            [
                .. Suspendable, .. Qmp.Arguments(socket), "-machine", "i8042=off", "-vga", "none", .. labels.SelectMany(label => (string[])["-drive", $"if=none,id={label},format=raw,file={ImageOf(label)}"]),
                "-device", "nvme,drive=NVME,serial=dknvme", "-device", "ide-hd,drive=SATA,bus=ide.2",
                "-device", "qemu-xhci,id=dkusb", "-device", "usb-hub,bus=dkusb.0,port=1", "-device", "usb-kbd,bus=dkusb.0,port=1.1",
                "-device", "usb-storage,bus=dkusb.0,port=1.2,drive=STICK", "-device", "usb-storage,bus=dkusb.0,port=2,drive=CARD,id=dkcard",
            ]);
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            var shell = new TypedShell(qemu, "x64");
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user usb-hid: device [0-9]+: keyboard");
            var places = new Dictionary<string, string>();
            foreach (var label in labels)
                places[label] = await SeeMountedAsync(label);
            var protection = await ReadIommuAsync();
            for (var i = 1; i <= Sleeps; i++)
            {
                await SleepAsync(i, null);
                Assert.Equal(protection, await ReadIommuAsync());
                foreach (var label in labels)
                    await shell.AskAsync($"append {places[label]}/notes.txt {label} {i}", $"(dk> )?appended to {places[label]}/notes.txt");
                await qmp.TypeAsync(["t", "i", "m", "e", "ret"], cancellation);
                await shell.SeeAsync(Utc, i);
            }

            Assert.Equal(0, qemu.CountLines("user .*(cannot go on after a sleep|starting it again|killed by a fault|is gone|does not work|did not come back).*"));
            await SleepAsync(Sleeps + 1, async () =>
            {
                await qmp.AskToUnplugAsync("dkcard", cancellation);
                await qmp.PlugInDiskAsync("usb-storage", "dkother", "dkusb.0", ImageOf("OTHER"), null, iommu, cancellation, "2");
            });
            await shell.SeeAsync("user storage: usb-storage\\S+ is gone.*");
            var other = await SeeMountedAsync("OTHER");
            await shell.AskAsync($"append {other}/other.txt here", $"(dk> )?appended to {other}/other.txt");
            Iommu.AssertQuiet("x64", iommu, qemu.OutputSoFar);
            await qemu.WriteInputAsync("shutdown\r");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, result.Transcript);
            foreach (var label in labels)
            {
                // It was taken out in use.
                var files = await FatImage.ReadAsync(ImageOf(label), isClean: label != "CARD", result.Transcript, cancellation);
                var notes = await File.ReadAllTextAsync(Path.Combine(files, "notes.txt"), cancellation);
                Assert.Equal(string.Concat(Enumerable.Range(1, Sleeps).Select(i => $"{label} {i}\n")), notes);
            }

            Assert.Equal(["other.txt"], Directory.GetFileSystemEntries(await FatImage.ReadAsync(ImageOf("OTHER"), isClean: true, result.Transcript, cancellation)).Select(Path.GetFileName));

            async Task SleepAsync(int time, Func<Task>? meanwhile)
            {
                await qemu.WriteInputAsync("power suspend\r");
                try
                {
                    await qmp.WakeWhenAsleepAsync(TimeSpan.FromSeconds(60), cancellation, meanwhile);
                }
                catch (OperationCanceledException)
                {
                    Assert.Fail($"The machine did not fall asleep the {time}. time.\n{qemu.OutputSoFar}");
                }

                await shell.SeeAsync("(dk> )?the machine is awake again", time);
            }

            // Whether it is on, and where its table is: Intel's status and root, AMD's table and control.
            async Task<string> ReadIommuAsync() => iommu switch
            {
                IommuKind.Usual => await qmp.ReadPhysicalAsync(0xFED9_001C, 3, cancellation),
                IommuKind.Amd => await qmp.ReadPhysicalAsync(0xFED8_0000, 2, cancellation) + await qmp.ReadPhysicalAsync(0xFED8_0018, 2, cancellation),
                _ => string.Empty,
            };

            async Task<string> SeeMountedAsync(string label)
            {
                await shell.SeeAsync($"user filesystem: \\S+ is mounted at /Volumes/\\S+, fat32 '{label}'");
                return Regex.Match(qemu.OutputSoFar, $"is mounted at (/Volumes/\\S+), fat32 '{label}'").Groups[1].Value;
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        string ImageOf(string label) => Path.Combine(directory, label + ".img");
    }

    /// <summary>
    /// The machine stays awake, and an NVMe drive that nothing uses is turned off (PCI's D3), as QEMU's cannot save power in any other way. The next request has it back.
    /// </summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AnIdleNvmeDriveIsOff(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-idle-{Guid.NewGuid():N}")).FullName;
        try
        {
            var image = Path.Combine(directory, "nvme.img");
            await FatImage.MakeAsync(image, "NVME", 1, cancellation);
            await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, qemuArguments:
                ["-drive", $"if=none,id=dkidle,format=raw,file={image}", "-device", "nvme,drive=dkidle,serial=dkidle"]);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user filesystem: nvme\\S+ is mounted at /Volumes/\\S+, fat32 'NVME'");
            var at = Regex.Match(qemu.OutputSoFar, "is mounted at (/Volumes/nvme\\S+), fat32 'NVME'").Groups[1].Value;
            await shell.AskAsync($"append {at}/idle.txt before", $"(dk> )?appended to {at}/idle.txt");
            await shell.SeeAsync("user nvme: the controller is turned off while nothing uses it");
            await shell.AskAsync($"append {at}/idle.txt after", $"(dk> )?appended to {at}/idle.txt", seconds: 20);
            await shell.AskAsync($"cat {at}/idle.txt", "(dk> )?after");
            Assert.Equal(1, qemu.CountLines("(dk> )?before"));
            Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A text that is on its way over the network when the machine falls asleep comes in full, over the same connection.</summary>
    [Theory]
    [InlineData("virtio-net-pci-non-transitional", "")]
    [InlineData("e1000e", "")]
    [InlineData("usb-net", ",bus=dkusb.0,port=1")]
    public async Task AConnectionStaysOpenAcrossSleeps(string card, string place)
    {
        const string Host = "10.0.2.2";
        const int Lines = 1000;
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-sleep-{Guid.NewGuid():N}")).FullName;
        try
        {
            var system = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), system);
            await using var server = new WebServer(null, null);
            server.Files["/lines.txt"] = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(1, Lines).Select(i => $"line {i} {new string('.', 60)}\n")));
            var isHalf = new TaskCompletionSource();
            var isAwake = new TaskCompletionSource();
            server.Halfway = () =>
            {
                isHalf.SetResult();
                return isAwake.Task;
            };
            var socket = Qmp.NewSocketPath();
            await using var qemu = Qemu.StartTestImage("x64", image: system, interactive: true, qemuArguments:
                [.. Suspendable, .. Qmp.Arguments(socket), "-device", "qemu-xhci,id=dkusb", "-netdev", "user,id=net0", "-device", $"{card},netdev=net0{place}"]);
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            var shell = new TypedShell(qemu, "x64");
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
            await shell.AskAsync("net", ".*10\\.0\\.2\\.15.*");
            await shell.AskAsync("app allow fetch network-local", "(dk> )?fetch: network-local: yes");
            await qemu.WriteInputAsync($"run fetch http://{Host}:{server.Port}/lines.txt\r");
            await isHalf.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellation);
            for (var i = 1; i <= Sleeps; i++)
            {
                await qemu.WriteInputAsync("power suspend\r");
                await qmp.WakeWhenAsleepAsync(TimeSpan.FromSeconds(60), cancellation);
                await shell.SeeAsync("(dk> )?the machine is awake again", i);
            }

            isAwake.SetResult();
            await shell.SeeAsync($"line {Lines} \\.+");
            // It checks that it has every piece. The lines cannot be counted: those of the log can be in the middle of one.
            await shell.SeeAsync("fetch ended with status 0");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AMachineThatCannotSaysSo(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "sleep");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, result.Transcript);
        Assert.True(SerialOutput.HasLine(SerialOutput.Lines(result.StandardOutput), "boot stopped: sleep: not possible here"), result.Transcript);
        Assert.Equal(Qemu.FailureExitCode, result.ExitCode);
    }
}
