using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Ps2
{
    /// <summary>
    /// The x86 i8042 and the PS/2 keyboard and mouse behind it (#55), reported by the ACPI subsystem as PNP0303 with ports
    /// 0x60 and 0x64 and lines 1 and 12. It brings the controller up (<see cref="I8042"/>), keeps the keyboard in scan
    /// code set 2 with translation off (<see cref="ScanCodeSet2"/>), detects the IntelliMouse wheel and five buttons
    /// (<see cref="MousePackets"/>), and feeds Input from a thread per line. Built for every architecture, it is only ever
    /// matched on x64, the one platform that reports an i8042.
    /// </summary>
    [Driver("ps2", Version = "0.1.0")]
    [MatchAcpi("PNP0303")]
    [BootStart]
    [Requires(DriverResources.IoPorts | DriverResources.Irq)]
    [Feeds(DriverFeeds.Input)]
    internal sealed class Ps2Driver : IDriver, IResumableDriver
    {
        private const byte ButtonCount = 5;

        private ScanCodeSet2 _keyboard = new ScanCodeSet2();
        private I8042 _controller;
        private MousePackets _mouse;
        private InputProxy _input;
        private byte _buttons;
        private readonly System.Collections.Generic.List<KeyCode> _held = new System.Collections.Generic.List<KeyCode>();
        private bool _isSuspended;              // under the lock
        private Lock _lock;

        private static int Main() => DriverHost.Run(new Ps2Driver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            if (_controller != null)
                return Status.AlreadyExists;
            var status = device.OpenPorts(0, out var data);
            RegisterBlock control = null;
            if (status == Status.Ok)
                status = device.OpenPorts(1, out control);
            if (status == Status.Ok)
                status = device.Input(out _input);
            if (status != Status.Ok)
                return status;

            var controller = new I8042(data, control, () => Thread.Sleep(1));
            if (!controller.Initialise(out var problem))
            {
                Debug.Print("" + problem);
                return Status.NotFound;
            }

            _controller = controller;
            _mouse = new MousePackets(controller.MouseId);
            if (controller.KeyboardReady && device.LineInterrupt(0, out var keyboardLine) == Status.Ok)
                Thread.Start(() => Serve(keyboardLine));
            if (controller.MouseReady && device.LineInterrupt(1, out var mouseLine) == Status.Ok)
                Thread.Start(() => Serve(mouseLine));
            controller.EnableInterrupts();
            Drain();
            Debug.Print("keyboard " + (controller.KeyboardReady ? "ready" : "absent") + ", mouse "
                + (controller.MouseReady ? "ready with id " + controller.MouseId : "absent") + (controller.HasSecondPort ? string.Empty : " (one port)"));
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend()
        {
            _lock.Enter();
            _isSuspended = true;
            _lock.Exit();
            return Status.Ok;
        }

        /// <summary>Sets the controller and both devices up again. What was held down when the machine fell asleep has been let go since.</summary>
        public Status Resume()
        {
            var problem = string.Empty;
            _lock.Enter();
            var isBack = _controller == null || _controller.Initialise(out problem);
            if (isBack && _controller != null)
            {
                foreach (var code in _held)
                    _input.Key(code, false);
                _held.Clear();
                _keyboard = new ScanCodeSet2();
                _mouse = new MousePackets(_controller.MouseId);
                for (byte button = 0; button < ButtonCount; button++)
                {
                    if ((_buttons & 1 << button) != 0)
                        _input.Button(button, false);
                }

                _buttons = 0;
                _controller.EnableInterrupts();
            }

            _isSuspended = false;
            _lock.Exit();
            if (!isBack)
            {
                Debug.Print("" + problem);
                return Status.DeviceError;
            }

            if (_controller != null)
                Drain();
            return Status.Ok;
        }

        private void Serve(Irq line)
        {
            while (line.Wait() == Status.Ok)
            {
                Drain();
                line.Acknowledge();
            }
        }

        // Every byte waiting, from either port: both lines share the one data port, so whichever thread wakes takes them all.
        private void Drain()
        {
            _lock.Enter();
            while (!_isSuspended && _controller.TryTake(out var value, out var fromMouse))
            {
                if (fromMouse)
                    Mouse(value);
                else if (_keyboard.Feed(value, out var code, out var down))
                    Key(code, down);
            }

            _lock.Exit();
        }

        private void Key(KeyCode code, bool isDown)
        {
            _held.Remove(code);
            if (isDown)
                _held.Add(code);
            _input.Key(code, isDown);
        }

        private void Mouse(byte value)
        {
            if (!_mouse.Feed(value, out var dx, out var dy, out var wheel, out var buttons))
                return;
            if (dx != 0 || dy != 0)
                _input.PointerMove(dx, dy);
            if (wheel != 0)
                _input.Wheel(0, wheel);
            for (byte button = 0; button < ButtonCount; button++)
            {
                var mask = (byte)(1 << button);
                if ((buttons & mask) != (_buttons & mask))
                    _input.Button(button, (buttons & mask) != 0);
            }

            _buttons = buttons;
        }
    }
}
