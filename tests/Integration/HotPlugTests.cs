using System.Buffers.Binary;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Disks that come and go while the system runs (#72): a virtio-blk disk and an NVMe drive, each with a partition, behind PCIe root ports.
/// volume-tests (tests/UserPrograms/VolumeTests, HotPlug) uses them and says when this is to plug them in, press their slot's button or
/// pull them out. After each orderly removal every change is in the disk's file; a disk that takes no write does not leave.
/// </summary>
public sealed class HotPlugTests
{
    private const int Sector = 512;
    private const int DiskBytes = 4 * 1024 * 1024;
    private const int FirstBlock = 64;

    // Where HotPlug writes, in a volume's blocks.
    private const int FlushedAt = 16;
    private const int PressedAt = 48;
    private const int EjectedAt = 56;
    private const int RefusedAt = 72;
    private const int FewBlocks = 3;

    // Of a PCI Express capability: the slot's registers (research/index.md).
    private const byte ExpressCapability = 0x10;
    private const int SlotControl = 0x18;
    private const int PowerAndIndicatorsOff = 0x3 << 6 | 0x3 << 8 | 1 << 10;

    private const int FirstSlot = 0x10;
    private static readonly string[] Names = ["virtio", "nvme"];
    private static readonly string[] Drivers = ["virtio-blk-pci", "nvme"];

    public static TheoryData<string, bool> Machines => new()
    {
        { "x64", true },
        { "x64", false },
        { "arm64", true },
        { "riscv64", true },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task DisksAreUsedAsTheyComeAndGo(string arch, bool isNative)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.RepositoryRoot, "out", $"test-hot-plug-{Guid.NewGuid():N}"));
        try
        {
            var disks = new Dictionary<string, byte[]>();
            foreach (var name in Names.Append("steady"))
                disks[name] = await MakeAsync(directory.FullName, name, cancellation);
            var socket = Qmp.NewSocketPath();
            var memorySocket = Qmp.NewSocketPath();
            // q35 leaves its slots to the firmware's methods unless it is told not to.
            string[] owner = arch == "x64" && isNative ? ["-global", "ICH9-LPC.acpi-pci-hotplug-with-bridge-support=off"] : [];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments:
            [
                .. CapabilityTests.FourCpus, .. owner, .. Qmp.Arguments(socket), .. PhysicalMemory.Arguments(memorySocket),
                "-blockdev", $"driver=raw,node-name=dksteady,file.driver=file,file.filename={PathOf(directory.FullName, "steady")}",
                "-device", "virtio-blk-pci,drive=dksteady,disable-legacy=on",
                .. Names.SelectMany((name, i) => new[] { "-device", $"pcie-root-port,id=slot-{name},chassis={i + 1},slot={i + 1},addr=0x{FirstSlot + i:x}" }),
            ], scenario: "hot-plug");
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);

            for (var i = 0; i < Names.Length; i++)
            {
                var name = Names[i];
                var expected = disks[name];

                await PlugInAsync(i, 1);
                await SeeAsync($"{name}: press the button now", 1);
                await qmp.AskToUnplugAsync(name, cancellation);
                await SeeAsync($"{name} left in order", 1);
                Invert(expected, FlushedAt);
                Invert(expected, PressedAt);
                await CheckAsync(name, expected);

                // The first ejection finds this block unwritten and cannot write it, so the disk has to stay.
                var isRefused = isNative && name == "virtio";
                await PlugInAsync(i, 2, isRefused ? FirstBlock + RefusedAt : null);
                if (!isNative)
                {
                    await SeeAsync($"{name}: press the button now", 2);
                    await qmp.AskToUnplugAsync(name, cancellation);
                }

                await SeeAsync(isNative ? $"{name} was ejected" : $"{name} left in order", isNative ? 1 : 2);
                Invert(expected, EjectedAt);
                if (name == "virtio")
                    Invert(expected, RefusedAt);
                if (isRefused)
                    await SeeAsync($"{name} stayed, as it could not be written to", 1);

                await CheckAsync(name, expected);

                if (isNative)
                {
                    await PlugInAsync(i, 3);
                    await SeeAsync($"{name}: pull it out now", 1);
                    await Task.Delay(300, cancellation);        // with writes under way
                    await PullOutAsync(i);
                    await SeeAsync($"{name} was pulled out", 1);
                    Assert.False(await qmp.HasDeviceAsync(name, cancellation), qemu.OutputSoFar);
                }

                await PlugInAsync(i, isNative ? 4 : 3);
                await SeeAsync($"{name} came back every time", 1);
            }

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the hot-plug scenario did not finish.\n{result.Transcript}");
            Assert.True(SerialOutput.HasLine(SerialOutput.Lines(result.StandardOutput), "init exited with status 0"), result.Transcript);
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");

            async Task SeeAsync(string text, int count) =>
                Assert.True(await qemu.WaitForLinesAsync("user volume-tests: " + text, count, Qemu.BootTimeout, cancellation), $"{arch}: not {count} lines of '{text}'.\n{qemu.OutputSoFar}");

            async Task PlugInAsync(int index, int count, int? failsOnceAt = null)
            {
                await SeeAsync($"{Names[index]}: plug it in now", count);
                // The system says that it is done with a disk a moment before the slot loses its power, which is when QEMU takes it out.
                await GoneAsync(Names[index]);
                await qmp.PlugInDiskAsync(Drivers[index], Names[index], $"slot-{Names[index]}", PathOf(directory.FullName, Names[index]), failsOnceAt, cancellation);
            }

            async Task GoneAsync(string name)
            {
                for (var end = DateTime.UtcNow + TimeSpan.FromSeconds(20); await qmp.HasDeviceAsync(name, cancellation); await Task.Delay(20, cancellation))
                    Assert.True(DateTime.UtcNow < end, $"{arch}: {name} was not let out of its slot.\n{qemu.OutputSoFar}");
            }

            async Task CheckAsync(string name, byte[] expected)
            {
                await GoneAsync(name);
                var actual = await File.ReadAllBytesAsync(PathOf(directory.FullName, name), cancellation);
                var at = expected.AsSpan().CommonPrefixLength(actual);
                Assert.True(at == expected.Length, $"{arch}: {name} differs at sector {at / Sector}.\n{qemu.OutputSoFar}");
            }

            // QEMU lets go of a card at once when its slot loses its power; the system did not do that, so it is taken by surprise.
            async Task PullOutAsync(int index)
            {
                var port = await qmp.ConfigurationSpaceAsync(cancellation) + ((ulong)(FirstSlot + index) << 15);
                await using var memory = await PhysicalMemory.ConnectAsync(memorySocket, cancellation);
                var at = (await memory.ReadAsync(port + 0x34, 1, cancellation))[0];
                while ((await memory.ReadAsync(port + at, 1, cancellation))[0] != ExpressCapability)
                {
                    at = (await memory.ReadAsync(port + at + 1, 1, cancellation))[0];
                    Assert.NotEqual(0, at);
                }

                var control = BinaryPrimitives.ReadUInt16LittleEndian(await memory.ReadAsync(port + at + SlotControl, 2, cancellation));
                var off = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(off, (ushort)(control | PowerAndIndicatorsOff));
                await memory.WriteAsync(port + at + SlotControl, off, cancellation);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string PathOf(string directory, string name) => Path.Combine(directory, name + ".img");

    // The pattern of volume-tests' Volume, then the table over it.
    private static async Task<byte[]> MakeAsync(string directory, string name, CancellationToken cancellation)
    {
        var bytes = new byte[DiskBytes];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(i / Sector * 31 + i % Sector * 7);
        await File.WriteAllBytesAsync(PathOf(directory, name), bytes, cancellation);
        var script = Path.Combine(directory, name + ".sfdisk");
        await File.WriteAllTextAsync(script, $"label: gpt\nstart={FirstBlock}, size=3000, name=\"{name}\"\n", cancellation);
        var made = await ExternalProcess.RunAsync("bash",
            ["-c", "sfdisk --quiet --wipe always --wipe-partitions never \"$1\" < \"$2\"", "sfdisk", PathOf(directory, name), script], directory, TimeSpan.FromSeconds(30), cancellation);
        Assert.True(made.ExitCode == 0, made.Transcript);
        return await File.ReadAllBytesAsync(PathOf(directory, name), cancellation);
    }

    private static void Invert(byte[] bytes, int block)
    {
        foreach (ref var b in bytes.AsSpan((FirstBlock + block) * Sector, FewBlocks * Sector))
            b = (byte)~b;
    }
}
