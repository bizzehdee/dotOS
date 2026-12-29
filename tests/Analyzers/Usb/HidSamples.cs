using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Tests.Analyzers.Usb;

/// <summary>Report descriptors in the ways that devices write them.</summary>
internal static class HidSamples
{
    /// <summary>Eight modifiers, a spare byte, lights, and six keys: QEMU's, and most others'.</summary>
    public static byte[] Keyboard => Bytes("05 01 09 06 A1 01 75 01 95 08 05 07 19 E0 29 E7 15 00 25 01 81 02 95 01 75 08 81 01 95 05 75 01 05 08 19 01 29 05 91 02 95 01 75 03 91 01"
        + " 95 06 75 08 15 00 25 FF 05 07 19 00 29 FF 81 00 C0");

    /// <summary>Three buttons, X, Y and a wheel of a byte each.</summary>
    public static byte[] Mouse => Bytes("05 01 09 02 A1 01 09 01 A1 00 05 09 19 01 29 03 15 00 25 01 95 03 75 01 81 02 95 01 75 05 81 01 05 01 09 30 09 31 09 38 15 81 25 7F 75 08"
        + " 95 03 81 06 C0 C0");

    /// <summary>
    /// A gaming mouse: report 1 has eight buttons, X and Y of 16 bits, the wheel, and the wheel's tilt; report 2 a bit for each of 104 keys and
    /// the modifiers; report 3 media keys; report 4 is its maker's.
    /// </summary>
    public static byte[] GamingMouse => Bytes("05 01 09 02 A1 01 85 01 09 01 A1 00 05 09 19 01 29 08 15 00 25 01 75 01 95 08 81 02 05 01 16 01 80 26 FF 7F 75 10 95 02 09 30 09 31 81 06"
        + " 15 81 25 7F 75 08 95 01 09 38 81 06 05 0C 0A 38 02 95 01 81 06 C0 C0"
        + " 05 01 09 06 A1 01 85 02 05 07 15 00 25 01 75 01 95 08 19 E0 29 E7 81 02 95 68 19 00 29 67 81 02 C0"
        + " 05 0C 09 01 A1 01 85 03 15 00 26 FF 02 19 00 2A FF 02 75 10 95 01 81 00 C0"
        + " 06 00 FF 09 01 A1 01 85 04 15 00 26 FF 00 75 08 95 13 09 01 81 02 C0");

    /// <summary>QEMU's usb-tablet: positions from 0 to 32767, and a wheel.</summary>
    public static byte[] Tablet => Bytes("05 01 09 02 A1 01 09 01 A1 00 05 09 19 01 29 03 15 00 25 01 95 03 75 01 81 02 95 01 75 05 81 01 05 01 09 30 09 31 15 00 26 FF 7F 35 00 46 FF 7F"
        + " 75 10 95 02 81 02 05 01 09 38 15 81 25 7F 35 00 45 00 75 08 95 01 81 06 C0 C0");

    public static byte[] Gamepad => Bytes("05 01 09 05 A1 01 05 09 19 01 29 08 15 00 25 01 75 01 95 08 81 02 05 01 09 30 09 31 15 81 25 7F 75 08 95 02 81 02 C0");

    public static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal));

    /// <summary>An interface with this report descriptor. It notes the class's requests in <see cref="SimulatedUsbDevice.Requests"/>.</summary>
    public static SimulatedUsbDevice Hid(this SimulatedUsbDevice device, byte subclass, byte protocol, byte[] descriptor, int packet = 8)
    {
        var number = device.Endpoints.Count;
        var before = device.OnRequest;
        device.With(3, subclass, protocol, ((byte)(0x81 + number), 3, packet, 10));
        // Between the interface's descriptor and the endpoint's.
        List<byte> all = [.. device.Configuration];
        all.InsertRange(all.Count - 7, [9, 0x21, 0x11, 0x01, 0, 1, 0x22, (byte)descriptor.Length, (byte)(descriptor.Length >> 8)]);
        (all[2], all[3]) = ((byte)all.Count, (byte)(all.Count >> 8));
        device.Configuration = [.. all];
        device.OnRequest = (setup, data) => (byte)(setup >> 32) != number ? before?.Invoke(setup, data) : (setup & 0xFFFF_FFFF) switch
        {
            0x2200_0681 => descriptor,
            0x0000_0B21 or 0x0001_0B21 when subclass == 1 => [],
            0x0000_0A21 => [],
            _ => null,
        };
        return device;
    }
}

/// <summary>Input, which writes down what it is told.</summary>
internal sealed class NotedInput : IInput
{
    private readonly List<string> _events = [];

    /// <summary>What came since the last time.</summary>
    public string[] Take()
    {
        lock (_events)
        {
            string[] all = [.. _events];
            _events.Clear();
            return all;
        }
    }

    public int Count
    {
        get
        {
            lock (_events)
                return _events.Count;
        }
    }

    public Status Key(KeyCode code, bool down) => Note($"{(down ? "+" : "-")}{code}");

    public Status PointerMove(int dx, int dy) => Note($"move {dx} {dy}");

    public Status PointerAbsolute(int x, int y) => Note($"at {x} {y}");

    public Status Button(byte button, bool down) => Note($"{(down ? "+" : "-")}button {button}");

    public Status Wheel(int dx, int dy) => Note($"wheel {dx} {dy}");

    public Status Subscribe(Notification ready, out ulong subscription) => throw new NotSupportedException();

    public Status Next(ulong subscription, out InputEventKind kind, out KeyCode code, out Modifiers modifiers, out char character, out int x, out int y, out byte button) =>
        throw new NotSupportedException();

    public Status Dropped(ulong subscription, out ulong count) => throw new NotSupportedException();

    public Status Unsubscribe(ulong subscription) => throw new NotSupportedException();

    public Status SetKeymap(string name) => throw new NotSupportedException();

    public Status SetDisplay(bool isRunning) => Status.NotImplemented;

    private Status Note(string what)
    {
        lock (_events)
            _events.Add(what);
        return Status.Ok;
    }
}
