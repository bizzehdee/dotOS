using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The Display subsystem (#94) as a person at the screen, the keyboard and the mouse uses it: what the shell writes is there, what they type gets to it, the pointer
/// moves, a trusted prompt is shown and answered, and all of it again after the framebuffer's driver, Console, Display and Input ended one after the other. x64 has a PS/2
/// keyboard and mouse, the others USB ones.
/// </summary>
public sealed partial class DisplayTests
{
    private const string Showing = "user display: showing on boot-framebuffer.0, [0-9]+x[0-9]+";
    private const string Prompt = "[ DotKernel trusted prompt ]";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(60);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonAtTheMachineSeesAndUsesTheConsole(string arch)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        string[] devices = arch == "x64" ? [] : ["-device", "qemu-xhci,id=dkusb", "-device", "usb-kbd,bus=dkusb.0", "-device", "usb-mouse,bus=dkusb.0"];
        var (qemu, port) = DeployTests.Start(arch, [.. Qmp.Arguments(socket), .. devices]);
        await using var running = qemu;
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user display: holds endpoint\\(receive\\)( endpoint\\(send\\)){3}");
        await shell.SeeAsync(Showing);
        await shell.SeeAsync("user deploy: listening on virtio-console.0");
        await shell.SeeAsync("user device: the drivers on the disk are known");
        if (arch == "x64")
        {
            await shell.SeeAsync("user device: ps2 added node .*");
        }
        else
        {
            await shell.SeeAsync("user usb-hid: device [0-9]+: keyboard");
            await shell.SeeAsync("user usb-hid: device [0-9]+: mouse");
        }

        await SeeOnScreenAsync(lines => lines.Any(line => line.StartsWith("DotKernel shell;", StringComparison.Ordinal)), "the shell's first line");
        await TypeAndSeeAsync();

        // Nothing is drawn of a pointer before there is one, and where it was the picture is whole again.
        Assert.Null(ScreenText.Pointer(await qmp.ScreendumpAsync(cancellation)));
        var first = await MoveAsync(30, 20, null);
        var second = await MoveAsync(-10, 15, first);
        Assert.True(second.X < first.X && second.Y > first.Y, $"{arch}: from {first} the pointer went to {second}");
        for (var i = 0; i < 8; i++)
            await qmp.MoveAsync(-120, -120, cancellation);
        await SeeAsync(screen => ScreenText.Pointer(screen) == (0, 0), "the pointer in the corner");
        // QEMU's USB mouse adds up what the machine has not asked for yet: this move must not become one with those.
        await Task.Delay(2000, cancellation);
        await MoveAsync(100, 100, (0, 0));

        // The owner answers at the machine, and nobody else sees the answer.
        var asked = DeployTests.DeployAsync(port, "package-app-1.0.0.dkpkg");
        await SeeAsync(screen => ScreenText.Lines(screen, isInverse: true).Any(line => line.Trim() == Prompt), "the trusted prompt");
        await qmp.TypeAsync(["n", "ret"], cancellation);
        Assert.Equal((false, "not installed: the owner did not allow it"), await asked);
        await TypeAndSeeAsync();

        await shell.AskAsync("drv kill boot-framebuffer", "user device: boot-framebuffer ended unexpectedly; restarting it");
        await shell.SeeAsync(Showing, 2);
        await TypeAndSeeAsync();

        // Init kills Console once the shell has ended twice, then with each further time Display and Input.
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.AskAsync("exit", "user init: restarted console");
        await shell.SeeAsync("user console: serving", 2);
        await TypeAndSeeAsync();

        var shown = qemu.CountLines(Showing);
        await shell.AskAsync("exit", "user init: restarted display");
        await shell.SeeAsync(Showing, shown + 1);
        // The new one has the text from before.
        await SeeOnScreenAsync(lines => lines.Count(line => Utc().IsMatch(line)) > 0, "the text from before Display ended");
        await TypeAndSeeAsync();

        await shell.AskAsync("exit", "user init: restarted input");
        await TypeAndSeeAsync();
        await MoveAsync(20, 20, null);

        Assert.Equal(0, qemu.CountLines("user device-tests: an event went past Display"));
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);

        // On the keyboard, and the answer on the screen. Again when nothing came: an Input that has just started has no subscriber for a moment.
        async Task TypeAndSeeAsync()
        {
            var before = Times(await qmp.ScreendumpAsync(cancellation));
            for (var attempt = 0; attempt < 4; attempt++)
            {
                await qmp.TypeAsync(["t", "i", "m", "e", "ret"], cancellation);
                if (await IsSeenAsync(screen => Times(screen) is var times && (times.Count > before.Count || !times.SequenceEqual(before)), TimeSpan.FromSeconds(10)))
                    return;
            }

            Assert.Fail(await DescribeAsync("the answer to what was typed"));
        }

        async Task<(int X, int Y)> MoveAsync(int dx, int dy, (int X, int Y)? from)
        {
            await qmp.MoveAsync(dx, dy, cancellation);
            (int X, int Y)? to = null;
            await SeeAsync(screen => (to = ScreenText.Pointer(screen)) != null && to != from, "the pointer somewhere else");
            // The acceleration (#56) can still be on its way in a second packet.
            await Task.Delay(500, cancellation);
            return ScreenText.Pointer(await qmp.ScreendumpAsync(cancellation)) ?? to!.Value;
        }

        Task SeeOnScreenAsync(Func<string[], bool> isIt, string what) => SeeAsync(screen => isIt(ScreenText.Lines(screen)), what);

        async Task SeeAsync(Func<Screen, bool> isIt, string what)
        {
            if (!await IsSeenAsync(isIt, StepTimeout))
                Assert.Fail(await DescribeAsync(what));
        }

        async Task<bool> IsSeenAsync(Func<Screen, bool> isIt, TimeSpan patience)
        {
            var deadline = DateTime.UtcNow + patience;
            do
            {
                if (isIt(await qmp.ScreendumpAsync(cancellation)))
                    return true;
                await Task.Delay(250, cancellation);
            }
            while (DateTime.UtcNow < deadline);
            return false;
        }

        async Task<string> DescribeAsync(string what) =>
            $"{arch}: never on the screen: {what}. It has:\n{string.Join('\n', ScreenText.Lines(await qmp.ScreendumpAsync(cancellation)))}\n---\n{qemu.OutputSoFar}";
    }

    private static List<string> Times(Screen screen) => [.. ScreenText.Lines(screen).Where(line => Utc().IsMatch(line))];

    [GeneratedRegex("^20[0-9][0-9]-[01][0-9]-[0-3][0-9] [0-2][0-9]:[0-5][0-9]:[0-5][0-9] UTC")]
    private static partial Regex Utc();
}
