using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DeviceTests
{
    /// <summary>
    /// The device drivers' checks (#55, the drivers scenario). Initial handles from Init: 3 Device (admin), 4 Console,
    /// 5 Input (subscriber), 6 Time. On every architecture: the clock driver set UTC (the harness compares it with the
    /// host's), and boot-framebuffer draws three squares (the harness reads them from a screendump). On x64 also: a
    /// Console write reaches the second UART (the harness reads its file), and keys and mouse events the harness injects
    /// through QMP reach Console and Input from ps2.
    /// </summary>
    internal static class DriverChecks
    {
        // The squares the harness looks for: 64 pixels a side along the top-left, red, green, then blue.
        private const uint Square = 64;
        private const ulong InputWaitNanoseconds = 30_000_000_000;
        private const ulong ScreendumpHoldMilliseconds = 5000;

        public static int Run(DeviceManagerProxy device)
        {
            var console = new ConsoleProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var input = new InputProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var time = new TimeProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3)));
            var x64 = Platform.Architecture == "x64";
            var clock = x64 ? "cmos-rtc" : Platform.Architecture == "arm64" ? "boot-clock" : "goldfish-rtc";

            var ok = Program.Check(Program.Eventually(() => Program.Running(device, clock, out var clocks) && clocks == 1), clock + " is not running with a clock");
            // Where an RTC driver runs, its reading must have replaced boot-clock's seed (#142); on arm64 the seed is all there is.
            var expected = Platform.Architecture == "arm64" ? UtcSource.Seed : UtcSource.Clock;
            ok &= Program.Check(Program.Eventually(() => time.Source(out var source) == Status.Ok && source == expected), "Time's UTC never came from the expected source");
            ok &= Program.Check(time.UtcNow(out var now) == Status.Ok && now / 1_000_000_000UL > 1_600_000_000UL, "Time's UTC was not set");
            if (time.UtcNow(out var utc) == Status.Ok)
                Debug.Print("device-tests: utc " + (utc / 1_000_000_000UL).ToString());

            ok &= Framebuffer(device);
            if (x64)
                ok &= SecondUart(device, console) & Keyboard(device, console, input);
            else
                Thread.Sleep(ScreendumpHoldMilliseconds);        // nothing else holds the machine up while the harness takes its screendump

            Debug.Print(ok ? "device-tests: drivers passed" : "device-tests: drivers failed");
            CurrentProcess.Exit(ok ? 0 : 1);
            return 1;
        }

        private static bool Framebuffer(DeviceManagerProxy device)
        {
            Endpoint endpoint = default;
            if (!Program.Check(Program.Eventually(() => device.OpenSession("boot-framebuffer.0", out endpoint) == Status.Ok), "boot-framebuffer never published the framebuffer"))
                return false;
            var display = new DisplayDeviceProxy(endpoint);
            var ok = Program.Check(display.Geometry(out var width, out var height, out var pitch, out var bits) == Status.Ok && width >= 3 * Square && height >= Square,
                "the framebuffer's geometry was refused or too small");
            ok &= Program.Check(display.Fill(0, 0, Square, Square, 0xFF0000) == Status.Ok && display.Fill(Square, 0, Square, Square, 0x00FF00) == Status.Ok,
                "Fill was refused");
            var blue = new byte[3 * Square];
            for (var i = 0; i < Square; i++)
                blue[3 * i + 2] = 0xFF;
            for (uint row = 0; row < Square && ok; row++)
                ok &= Program.Check(display.WriteRow(2 * Square, row, blue) == Status.Ok, "WriteRow was refused");
            ok &= Program.Check(display.Fill(width - 1, height - 1, 1000, 1000, 0) == Status.Ok, "a fill past the edge was not clipped");
            if (ok)
                Debug.Print("device-tests: framebuffer " + width + "x" + height + ", " + bits + " bits per pixel, pitch " + pitch + ", squares drawn");
            return ok;
        }

        private static bool SecondUart(DeviceManagerProxy device, ConsoleProxy console)
        {
            var ok = Program.Check(Program.Eventually(() => Program.Running(device, "uart16550", out var ports) && ports == 1), "uart16550 is not running with the PCI serial port");
            // Give Console a moment past uart16550's AddDevice, which attaches it.
            Thread.Sleep(200);
            ok &= Program.Check(console.Write("device-tests: through the second UART\n") == Status.Ok, "Console refused a write");
            return ok;
        }

        // The harness types "dk" and Enter, then moves the mouse right and down, clicks the left button, and scrolls down.
        private static bool Keyboard(DeviceManagerProxy device, ConsoleProxy console, InputProxy input)
        {
            var ok = Program.Check(Program.Eventually(() => Program.Running(device, "ps2", out var controllers) && controllers == 1), "ps2 is not running with the i8042");
            var lineReady = Notification.Create(out _);
            var eventReady = Notification.Create(out _);
            ok &= Program.Check(console.Open(lineReady.ForSignalling(out _), out var session) == Status.Ok, "Console refused a session");
            ok &= Program.Check(input.Subscribe(eventReady.ForSignalling(out _), out var subscription) == Status.Ok, "Input refused a subscription");
            if (!ok)
                return false;
            Debug.Print("device-tests: waiting for input");

            string line = null;
            bool moved = false, clicked = false, scrolled = false;
            var deadline = Clock.MonotonicNanoseconds + InputWaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline && (line == null || !moved || !clicked || !scrolled))
            {
                if (line == null && console.Read(session, out var read) == Status.Ok)
                    line = read;
                while (input.Next(subscription, out var kind, out _, out _, out _, out var x, out var y, out var button) == Status.Ok)
                {
                    moved |= kind == InputEventKind.PointerMove && x > 0 && y > 0;
                    clicked |= kind == InputEventKind.Button && button == 0;
                    scrolled |= kind == InputEventKind.Wheel && y > 0;
                }

                Thread.Sleep(20);
            }

            ok &= Program.Check(line == "dk", "the typed line was not \"dk\" but " + (line == null ? "nothing" : "\"" + line + "\""));
            ok &= Program.Check(moved, "no pointer motion right and down arrived");
            ok &= Program.Check(clicked, "no left button arrived");
            ok &= Program.Check(scrolled, "no downward wheel step arrived");
            if (ok)
                Debug.Print("device-tests: the keyboard and mouse reached Console and Input through ps2");
            return ok;
        }
    }
}
