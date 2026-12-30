using Xunit;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>
/// Somebody at the screen, the keyboard and the mouse of a system that stays up (#94), by QEMU's screenshots and input: x64 has a PS/2 keyboard and mouse, the others USB
/// ones. <see cref="Shell"/> is the serial line of the same machine.
/// </summary>
internal sealed class PersonAtScreen : IAsyncDisposable
{
    public const string Showing = "user display: showing on boot-framebuffer.0, [0-9]+x[0-9]+";
    /// <summary>Until Display says so, what is typed goes nowhere: the screen could be locked.</summary>
    public const string KnowsTheLock = "user display: knows whether there is a lock";
    private const int Largest = 40;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(60);

    private readonly string _arch;
    private readonly CancellationToken _cancellation = TestContext.Current.CancellationToken;

    private PersonAtScreen(string arch, ExternalProcess qemu, int port, Qmp qmp)
    {
        _arch = arch;
        Qemu = qemu;
        Port = port;
        Qmp = qmp;
        Shell = new TypedShell(qemu, arch);
    }

    public ExternalProcess Qemu { get; }

    public int Port { get; }

    public Qmp Qmp { get; }

    public TypedShell Shell { get; }

    /// <summary>A machine that is up, with its screen, keyboard and mouse at work.</summary>
    /// <param name="image">A disk to start from instead of the scenario's, which keeps what is written. No port for packages then.</param>
    public static async Task<PersonAtScreen> StartAsync(string arch, string scenario = "shell", string? image = null, params string[] more)
    {
        var socket = Qmp.NewSocketPath();
        string[] devices = arch == "x64" ? [] : ["-device", "qemu-xhci,id=dkusb", "-device", "usb-kbd,bus=dkusb.0", "-device", "usb-mouse,bus=dkusb.0"];
        string[] arguments = [.. Qmp.Arguments(socket), .. devices, .. more];
        var (qemu, port) = image == null ? DeployTests.Start(arch, scenario, arguments)
            : (Infrastructure.Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. arguments], image: image, interactive: true), 0);
        var person = new PersonAtScreen(arch, qemu, port, await Qmp.ConnectAsync(socket, StepTimeout, TestContext.Current.CancellationToken));
        var shell = person.Shell;
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync(Showing);
        await shell.SeeAsync(KnowsTheLock);
        if (image == null)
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

        return person;
    }

    /// <summary>Lower-case letters, spaces and dashes, then Enter.</summary>
    public async Task TypeLineAsync(string text)
    {
        foreach (var letter in text)
        {
            if (char.IsUpper(letter))
                await PressAsync("shift", Key(char.ToLowerInvariant(letter)));
            else
                await TypeAsync(letter);
        }

        await PressAsync("ret");
    }

    public Task TypeAsync(char letter) => Qmp.TypeAsync([Key(letter)], _cancellation);

    /// <summary>Keys pressed together, by QEMU's names.</summary>
    public Task PressAsync(params string[] keys) => Qmp.ChordAsync(_cancellation, keys);

    /// <summary>Opens the launcher, and waits until it is there: what is pressed before goes nowhere.</summary>
    public async Task OpenLauncherAsync()
    {
        var height = (await LookAsync()).Height;
        await PressAsync("meta_l");
        await SeeAsync(screen => screen.At(2, height - 38) == (0x20, 0x24, 0x2B), "the launcher");
    }

    /// <summary>Opens gui-app from the launcher, where it is the second in the list.</summary>
    public async Task OpenGuiAppAsync()
    {
        await OpenLauncherAsync();
        await PressAsync("down");
        await PressAsync("ret");
        await Shell.SeeAsync("user gui-app: is open");
    }

    public Task<Screen> LookAsync() => Qmp.ScreendumpAsync(_cancellation);

    public async Task SeeAsync(Func<Screen, bool> isIt, string what)
    {
        if (!await IsSeenAsync(isIt, StepTimeout))
            Assert.Fail(await DescribeAsync(what));
    }

    public Task SeeTextAsync(Func<string[], bool> isIt, string what) => SeeAsync(screen => isIt(ScreenText.Lines(screen)), what);

    public async Task<bool> IsSeenAsync(Func<Screen, bool> isIt, TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        do
        {
            if (isIt(await LookAsync()))
                return true;
            await Task.Delay(250, _cancellation);
        }
        while (DateTime.UtcNow < deadline);
        return false;
    }

    /// <summary>Moves the mouse, and gives where the pointer is then.</summary>
    public async Task<(int X, int Y)> MoveAsync(int dx, int dy, (int X, int Y)? from)
    {
        await Qmp.MoveAsync(dx, dy, _cancellation);
        (int X, int Y)? to = null;
        await SeeAsync(screen => (to = ScreenText.Pointer(screen)) != null && to != from, "the pointer somewhere else");
        // The acceleration (#56) can still be on its way in a second packet.
        await Task.Delay(500, _cancellation);
        return ScreenText.Pointer(await LookAsync()) ?? to!.Value;
    }

    /// <summary>Into the corner, from wherever it is.</summary>
    public async Task MoveToCornerAsync()
    {
        for (var i = 0; i < 8; i++)
            await Qmp.MoveAsync(-120, -120, _cancellation);
        await SeeAsync(screen => ScreenText.Pointer(screen) == (0, 0), "the pointer in the corner");
        // QEMU's USB mouse adds up what the machine has not asked for yet: the next move must not become one with those.
        await Task.Delay(2000, _cancellation);
    }

    /// <summary>Clicks at a place, or within a few pixels of it.</summary>
    public async Task ClickAtAsync(int x, int y)
    {
        await PointAtAsync(x, y);
        await Qmp.ClickAsync("left", _cancellation);
    }

    /// <summary>Pulls what is there to another place, or within a few pixels of it, and says how far the pointer went.</summary>
    public async Task<(int X, int Y)> PullAsync((int X, int Y) from, (int X, int Y) to)
    {
        var begin = await PointAtAsync(from.X, from.Y);
        await Qmp.PressAsync("left", true, _cancellation);
        var end = await PointAtAsync(to.X, to.Y);
        await Qmp.PressAsync("left", false, _cancellation);
        return (end.X - begin.X, end.Y - begin.Y);
    }

    private async Task<(int X, int Y)> PointAtAsync(int x, int y)
    {
        var at = ScreenText.Pointer(await LookAsync()) ?? await MoveAsync(1, 1, null);
        for (var tries = 0; tries < 60 && (Math.Abs(at.X - x) > 4 || Math.Abs(at.Y - y) > 4); tries++)
            at = await MoveAsync(Step(x - at.X), Step(y - at.Y), at);
        Assert.True(Math.Abs(at.X - x) <= 4 && Math.Abs(at.Y - y) <= 4, $"{_arch}: the pointer is at {at}, not at {x}, {y}.\n{Qemu.OutputSoFar}");
        return at;

        // Large steps go twice as far.
        static int Step(int distance) => Math.Abs(distance) <= 4 ? distance : Math.Clamp(distance / 2, -Largest, Largest);
    }

    public async Task<string> DescribeAsync(string what) =>
        $"{_arch}: never on the screen: {what}. It has:\n{string.Join('\n', ScreenText.Lines(await LookAsync()))}\n---\n{Qemu.OutputSoFar}";

    public async ValueTask DisposeAsync()
    {
        await Qmp.DisposeAsync();
        await Qemu.DisposeAsync();
    }

    private static string Key(char letter) => letter switch { ' ' => "spc", '/' => "slash", '-' => "minus", _ => letter.ToString() };
}
