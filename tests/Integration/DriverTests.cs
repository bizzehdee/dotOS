using System.Globalization;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The device drivers (#55), found through the platform's buses. device-tests checks from inside; this test drives QEMU
/// through QMP and checks what only the host can see:
/// - the clock driver (cmos-rtc, pl031-rtc, goldfish-rtc) set Time's UTC to the host's time;
/// - boot-framebuffer drew red, green and blue squares, read back from a screendump;
/// - on x64, a Console write reached the second UART (QEMU's pci-serial, written to a file), and the keys and mouse
///   events typed through QMP reached Console and Input through ps2.
/// arm64 runs with the device tree: under ACPI its PL031 is only in the DSDT, which needs AML (M10).
/// </summary>
public sealed class DriverTests
{
    private const int ExtraMoves = 2000;
    private static readonly TimeSpan MouseDrain = TimeSpan.FromSeconds(1);
    private const string Prefix = "user device-tests: ";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public static TheoryData<string, string, string[]> Machines => new()
    {
        { "x64", "cmos-rtc", [] },
        { "arm64", "boot-clock", ["-machine", "virt,gic-version=3,acpi=off"] },
        { "riscv64", "goldfish-rtc", [] },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task TheDriversSetTheClockDrawAndTakeInput(string arch, string clock, string[] machine)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        var uartFile = Path.Combine(Path.GetTempPath(), $"dk-uart-{Guid.NewGuid():N}.txt");
        List<string> arguments = [.. machine, .. Qmp.Arguments(socket)];
        if (arch == "x64")
            arguments.AddRange(["-chardev", $"file,id=dkuart2,path={uartFile}", "-device", "pci-serial,chardev=dkuart2"]);
        try
        {
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: arguments, scenario: "drivers");
            await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);

            var drawn = await qemu.WaitForLineAsync(Prefix + "framebuffer .*, squares drawn", StepTimeout, cancellation);
            var screen = drawn ? await qmp.ScreendumpAsync(cancellation) : null;
            var waiting = arch == "x64" && await qemu.WaitForLineAsync(Prefix + "waiting for input", StepTimeout, cancellation);
            if (waiting)
            {
                await qmp.TypeAsync(["d", "k", "ret"], cancellation);
                await qmp.MoveAsync(30, 20, cancellation);

                // Many more, each an interrupt: one lost between the driver's last read and its acknowledge stops all
                // input, and the click below then never arrives.
                for (var i = 0; i < ExtraMoves; i++)
                    await qmp.MoveAsync(i % 2 == 0 ? 1 : -1, 0, cancellation);
                // QEMU's mouse has room for four packets. A click that comes while it is full is never sent, and a turn of the wheel only with
                // the next event. So the guest gets time to read them all; input that has stopped does not come back by that.
                await Task.Delay(MouseDrain, cancellation);
                await qmp.ClickAsync("left", cancellation);
                await Task.Delay(MouseDrain, cancellation);
                await qmp.ClickAsync("wheel-down", cancellation);
            }

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            var lines = SerialOutput.Lines(result.StandardOutput);
            Assert.False(result.TimedOut, $"{arch}: the drivers scenario did not finish.\n{result.Transcript}");
            Assert.True(SerialOutput.HasLine(lines, $"user {clock}: (set UTC to|seeded UTC with) [0-9]+ s"), $"{arch}: {clock} did not set UTC.\n{result.Transcript}");
            AssertClockNearHost(arch, lines, result.Transcript);

            Assert.True(drawn && screen is not null, $"{arch}: boot-framebuffer never drew its squares.\n{result.Transcript}");
            AssertColour(screen!, 32, 32, red: true, green: false, blue: false, arch);
            AssertColour(screen!, 96, 32, red: false, green: true, blue: false, arch);
            AssertColour(screen!, 160, 32, red: false, green: false, blue: true, arch);

            if (arch == "x64")
            {
                Assert.True(waiting, $"x64: device-tests never waited for input.\n{result.Transcript}");
                Assert.Contains("through the second UART", await File.ReadAllTextAsync(uartFile, cancellation));
                Assert.True(SerialOutput.HasLine(lines, "user ps2: keyboard ready, mouse ready with id 4"), $"x64: ps2 did not find QEMU's five-button wheel mouse.\n{result.Transcript}");
                Assert.True(SerialOutput.HasLine(lines, Prefix + "the keyboard and mouse reached Console and Input through ps2"), $"x64: input did not arrive.\n{result.Transcript}");
            }

            Assert.True(SerialOutput.HasLine(lines, Prefix + "drivers passed"), $"{arch}: device-tests failed.\n{result.Transcript}");
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        }
        finally
        {
            File.Delete(uartFile);
            File.Delete(socket);
        }
    }

    private static void AssertClockNearHost(string arch, IReadOnlyList<string> lines, string transcript)
    {
        var line = lines.FirstOrDefault(l => l.StartsWith(Prefix + "utc ", StringComparison.Ordinal));
        Assert.True(line is not null, $"{arch}: device-tests never printed UTC.\n{transcript}");
        var seconds = long.Parse(line[(Prefix.Length + 4)..].Trim(), CultureInfo.InvariantCulture);
        var guest = DateTimeOffset.FromUnixTimeSeconds(seconds);
        var gap = (guest - DateTimeOffset.UtcNow).Duration();
        Assert.True(gap < ClockTolerance, $"{arch}: the guest's UTC {guest:u} is {gap} from the host's.");
    }

    // Lenient enough for a 16-bit framebuffer: the colour's channel high, the others low.
    private static void AssertColour(Screen screen, int x, int y, bool red, bool green, bool blue, string arch)
    {
        var (r, g, b) = screen.At(x, y);
        static bool Matches(byte value, bool on) => on ? value >= 0xC0 : value <= 0x40;
        Assert.True(Matches(r, red) && Matches(g, green) && Matches(b, blue),
            $"{arch}: the screendump's pixel ({x}, {y}) is #{r:x2}{g:x2}{b:x2}, not the square drawn there.");
    }
}
