namespace DotOS.Tests.Analyzers.Usb;

/// <summary>
/// A hub with its ports (#82), from USB 2.0 chapter 11 and USB 3.2 chapter 10: they have no power at first, a USB 2 device answers only after a
/// reset, and the changes of a port are announced until each is acknowledged. What its driver does wrong goes to <see cref="Mistakes"/>.
/// </summary>
internal sealed class SimulatedHub
{
    public const byte StatusIn = 0x81;

    private const uint Connected = 1;
    private const uint Enabled = 1 << 1;
    private const uint OverCurrent = 1 << 3;
    private const uint Reset = 1 << 4;
    private const uint WarmReset = 1 << 5;

    private readonly SimulatedController _controller;
    private readonly Port[] _ports;
    private uint _hubChanges;
    private bool _isTold;

    public SimulatedHub(SimulatedController controller, uint speed, int ports = 4)
    {
        _controller = controller;
        _ports = [.. Enumerable.Range(0, ports + 1).Select(_ => new Port())];
        Device = new SimulatedUsbDevice(0x0409, 0x55AA, speed, speed switch { SimulatedUsbDevice.Full => 8, SimulatedUsbDevice.High => 64, _ => 512 })
            .With(9, 0, 0, (StatusIn, 3, ports / 8 + 1, 8));
        Device.OnRequest = Answer;
        Device.Endpoints[StatusIn].Source = Changed;
        Device.PowerLost = () =>
        {
            (Depth, _hubChanges) = (null, 0);
            Device.Children.Clear();
            foreach (var port in _ports)
            {
                port.Device?.LosePower();
                (port.IsPowered, port.IsConnected, port.IsEnabled, port.Changes) = (false, false, false, 0);
            }
        };
    }

    public SimulatedUsbDevice Device { get; }

    public List<string> Mistakes { get; } = [];

    /// <summary>What was told to it in SET_HUB_DEPTH.</summary>
    public int? Depth { get; private set; }

    /// <summary>Resets that were asked for.</summary>
    public int Resets { get; private set; }

    /// <summary>It comes after the driver has read the port and before that acknowledges the change it has seen.</summary>
    public (int Port, SimulatedUsbDevice Device)? PlugInBeforeAcknowledged { get; set; }

    /// <summary>Refuses to say how a port is.</summary>
    public bool RefusesStatus { get; set; }

    private bool IsSuper => Device.Speed == SimulatedUsbDevice.Super;

    public void PlugIn(int port, SimulatedUsbDevice device) => Do(() =>
    {
        _ports[port].Device = device;
        Connect(port);
    });

    public void PullOut(int port) => Do(() => Disconnect(port));

    /// <summary>Both before anybody looked.</summary>
    public void Swap(int port, SimulatedUsbDevice device) => Do(() =>
    {
        Disconnect(port);
        _ports[port].Device = device;
        Connect(port);
    });

    /// <summary>The port is off, and its device still there.</summary>
    public void TurnOff(int port) => Do(() =>
    {
        _ports[port].IsEnabled = false;
        _ports[port].Changes |= Enabled;
        Device.Children.Remove(port);
    });

    /// <summary>Too much power was taken, for a moment: the port lost its own.</summary>
    public void Overload(int port) => Do(() =>
    {
        _ports[port].IsPowered = false;
        _ports[port].Changes |= OverCurrent;
        Disconnect(port);
    });

    /// <summary>Its own supply came or went.</summary>
    public void ChangePower() => Do(() => _hubChanges |= 1);

    public bool IsOn(int port) => _ports[port].IsEnabled;

    private void Do(Action what)
    {
        _controller.Act(what);
        _controller.Stir();
    }

    private void Connect(int number)
    {
        var port = _ports[number];
        if (port.Device is not { } device || !port.IsPowered || port.IsConnected)
            return;
        port.IsConnected = true;
        port.Changes |= Connected;
        if (IsSuper && !device.FailsReset)
            TurnOn(number, device);
    }

    private void Disconnect(int number)
    {
        var port = _ports[number];
        if (port.IsConnected)
            port.Changes |= Connected;
        (port.Device, port.IsConnected, port.IsEnabled) = (null, false, false);
        Device.Children.Remove(number);
    }

    private void TurnOn(int number, SimulatedUsbDevice device)
    {
        _ports[number].IsEnabled = true;
        Device.Children[number] = device;
        device.Reset();
    }

    // §11.12.4: nothing to say is no answer at all.
    private byte[]? Changed()
    {
        var map = new byte[(_ports.Length - 1) / 8 + 1];
        map[0] = (byte)(_hubChanges != 0 ? 1 : 0);
        for (var i = 1; i < _ports.Length; i++)
            map[i / 8] |= (byte)(_ports[i].Changes != 0 ? 1 << i % 8 : 0);
        if (map.All(bits => bits == 0))
            return null;
        // The endpoint is asked only now and then: the driver may have acknowledged this before the next time.
        if (PlugInBeforeAcknowledged is not null && _isTold)
            return null;
        _isTold = PlugInBeforeAcknowledged is not null;
        return map;
    }

    private byte[]? Answer(ulong setup, byte[] data)
    {
        var (type, request, value, index) = ((byte)setup, (byte)(setup >> 8), (int)(setup >> 16 & 0xFFFF), (int)(setup >> 32 & 0xFFFF));
        if (!Device.IsConfigured)
            Mistakes.Add("a request before it was configured");
        switch (type, request)
        {
            case (0xA0, 6) when value == (IsSuper ? 0x2A00 : 0x2900):
                return [9, (byte)(value >> 8), (byte)(_ports.Length - 1), 1 << 5, 0, 10, 0, 0, 0xFF];
            case (0x20, 12) when IsSuper:
                Depth = value;
                return [];
            case (0xA0, 0):
                return [0, 0, (byte)_hubChanges, 0];
            case (0x20, 1) when value < 2:
                _hubChanges &= ~(1u << value);
                return [];
            case (0xA3 or 0x23, _) when index == 0 || index >= _ports.Length:
                Mistakes.Add($"port {index} was asked for");
                return null;
            case (0xA3, 0):
                return RefusesStatus ? null : Status(_ports[index]);
            case (0x23, 3):
                return Set(index, value);
            case (0x23, 1):
                return Clear(_ports[index], index, value);
            case (0x23, 8):
                return [];
            default:
                Mistakes.Add($"request {setup:x}");
                return null;
        }
    }

    private byte[] Status(Port port)
    {
        if (IsSuper && Depth is null)
            Mistakes.Add("it does not know how deep it is");
        var speed = IsSuper || !port.IsEnabled ? 0u : port.Device!.Speed switch { SimulatedUsbDevice.Low => 1u << 9, SimulatedUsbDevice.High => 1u << 10, _ => 0u };
        var state = (port.IsConnected ? Connected : 0) | (port.IsEnabled ? Enabled : 0) | (port.IsPowered ? IsSuper ? 1u << 9 : 1u << 8 : 0) | speed;
        return [(byte)state, (byte)(state >> 8), (byte)port.Changes, (byte)(port.Changes >> 8)];
    }

    private byte[]? Set(int number, int feature)
    {
        var port = _ports[number];
        switch (feature)
        {
            case 8:
                port.IsPowered = true;
                Connect(number);
                return [];
            case 4 when !IsSuper:
            case 28 when IsSuper:
                Resets++;
                if (!port.IsPowered)
                    Mistakes.Add("a port without power was reset");
                if (port.Device is not { FailsReset: false } device || !port.IsConnected)
                    return [];
                TurnOn(number, device);
                port.Changes |= Reset | (IsSuper ? WarmReset : 0);
                return [];
            default:
                Mistakes.Add($"feature {feature} was set");
                return null;
        }
    }

    private byte[]? Clear(Port port, int number, int feature)
    {
        switch (feature)
        {
            case 1 when !IsSuper:
                port.IsEnabled = false;
                Device.Children.Remove(number);
                return [];
            case >= 16 and <= 20:
                if (feature == 16 && PlugInBeforeAcknowledged is { } late && late.Port == number)
                {
                    PlugInBeforeAcknowledged = null;
                    port.Device = late.Device;
                    Connect(number);
                }

                port.Changes &= ~(1u << feature - 16);
                return [];
            case 29 when IsSuper:
                port.Changes &= ~WarmReset;
                return [];
            default:
                Mistakes.Add($"feature {feature} was cleared");
                return null;
        }
    }

    private sealed class Port
    {
        public SimulatedUsbDevice? Device;
        public bool IsPowered;
        public bool IsConnected;
        public bool IsEnabled;
        public uint Changes;
    }
}
