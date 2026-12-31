namespace DotOS.Tests.Analyzers.Usb;

/// <summary>A USB device as a <see cref="SimulatedXhci"/> sees it (#81), from USB 2.0 chapter 9: it answers requests, and has endpoints (#82).</summary>
internal sealed class SimulatedUsbDevice(ushort vendor, ushort product, uint speed, int packetBytes)
{
    public const uint Full = 1;
    public const uint Low = 2;
    public const uint High = 3;
    public const uint Super = 4;

    private string? _serial;

    public uint Speed { get; } = speed;

    /// <summary>The most its default endpoint takes at once.</summary>
    public int PacketBytes { get; } = packetBytes;

    /// <summary>Its port cannot be reset.</summary>
    public bool FailsReset { get; set; }

    /// <summary>Does not take an address.</summary>
    public bool FailsAddress { get; set; }

    /// <summary>The controller never says how its address went.</summary>
    public bool HangsAddress { get; set; }

    /// <summary>Never answers a request.</summary>
    public bool IsSilent { get; set; }

    /// <summary>Refuses every request.</summary>
    public bool Stalls { get; set; }

    /// <summary>Refuses to have a halt cleared, though it does, as QEMU's keyboard.</summary>
    public bool RefusesClear { get; set; }

    /// <summary>It was reset, and answers to address 0.</summary>
    public bool IsWaitingForAddress { get; set; }

    public bool IsConfigured { get; private set; }

    /// <summary>What it is known by among others of its kind; null when it has none.</summary>
    public string? Serial
    {
        get => _serial;
        set => (_serial, Descriptor[16]) = (value, (byte)(value is null ? 0 : 3));
    }

    /// <summary>What else it forgets without power.</summary>
    public Action? PowerLost { get; set; }

    public void LosePower()
    {
        Reset();
        IsWaitingForAddress = false;
        PowerLost?.Invoke();
    }

    /// <summary>Every request, in order.</summary>
    public List<ulong> Requests { get; } = [];

    public Dictionary<byte, SimulatedEndpoint> Endpoints { get; } = [];

    /// <summary>By port, when it is a hub.</summary>
    public Dictionary<int, SimulatedUsbDevice> Children { get; } = [];

    public bool IsHub => Configuration[14] == 9;

    /// <summary>What it does with a class's or vendor's request: the answer, or null to refuse it.</summary>
    public Func<ulong, byte[], byte[]?>? OnRequest { get; set; }

    public byte[] Descriptor { get; set; } =
    [
        18, 1, 0x00, 0x02, 0, 0, 0, (byte)(speed == Super ? 9 : packetBytes), (byte)vendor, (byte)(vendor >> 8), (byte)product, (byte)(product >> 8), 0, 1, 0, 0, 0, 1,
    ];

    /// <summary>A single interface without endpoints, until <see cref="With"/>.</summary>
    public byte[] Configuration { get; set; } = [9, 2, 18, 0, 1, 1, 0, 0x80, 50, 9, 4, 0, 0, 0, 0xFF, 0, 0, 0];

    /// <summary>Those that can be chosen besides the first.</summary>
    public List<byte[]> OtherConfigurations { get; } = [];

    /// <summary>One more interface, with its endpoints as address, type, packet size and interval.</summary>
    public SimulatedUsbDevice With(byte kind, byte subclass, byte protocol, params (byte Address, byte Type, int Packet, byte Interval)[] endpoints)
    {
        var isFirst = Endpoints.Count == 0 && Configuration.Length == 18 && Configuration[14] == 0xFF;
        List<byte> all = [.. isFirst ? Configuration[..9] : Configuration];
        all.AddRange([9, 4, (byte)(isFirst ? 0 : all[4]), 0, (byte)endpoints.Length, kind, subclass, protocol, 0]);
        foreach (var (address, type, packet, interval) in endpoints)
        {
            all.AddRange([7, 5, address, type, (byte)packet, (byte)(packet >> 8), interval]);
            if (Speed == Super)
                all.AddRange([6, 0x30, 0, 0, 0, 0]);
            Endpoints[address] = new SimulatedEndpoint(packet);
        }

        all[4] = (byte)(isFirst ? 1 : all[4] + 1);
        (all[2], all[3]) = ((byte)all.Count, (byte)(all.Count >> 8));
        Configuration = [.. all];
        return this;
    }

    public int PacketOf(byte endpoint) => Endpoints.TryGetValue(endpoint, out var found) ? found.PacketBytes & 0x7FF : 0;

    /// <summary>Its port was reset.</summary>
    public void Reset()
    {
        IsWaitingForAddress = true;
        IsConfigured = false;
        foreach (var child in Children.Values)
            child.IsWaitingForAddress = false;          // it has no power for a moment
        foreach (var endpoint in Endpoints.Values)
            (endpoint.Sequence, endpoint.IsHalted) = (0, false);
    }

    /// <summary>What it sends back, nothing for a request without data from it; null when it refuses.</summary>
    public byte[]? Answer(ulong setup, byte[] data)
    {
        Requests.Add(setup);
        var (type, request, value, index) = ((byte)setup, (byte)(setup >> 8), (ushort)(setup >> 16), (byte)(setup >> 32));
        switch (type, request)
        {
            case (0x80, 6) when value == 0x100:
                return Descriptor;
            case (0x80, 6) when value == 0x200:
                return Configuration;
            case (0x80, 6) when value > 0x200 && value <= 0x200 + OtherConfigurations.Count:
                return OtherConfigurations[value - 0x201];
            case (0x80, 6) when value == 0x300 && Serial is not null:
                return [4, 3, 9, 4];
            case (0x80, 6) when value == 0x303 && index == 9 && Serial is not null:
                return [(byte)(2 + 2 * Serial.Length), 3, .. System.Text.Encoding.Unicode.GetBytes(Serial)];
            case (0x00, 9):
                IsConfigured = value == Configuration[5] || OtherConfigurations.Exists(each => each[5] == value);
                foreach (var each in Endpoints.Values)
                    (each.Sequence, each.IsHalted) = (0, false);
                return IsConfigured ? [] : null;
            case (0x02, 1) when value == 0 && Endpoints.TryGetValue(index, out var endpoint):
                (endpoint.Sequence, endpoint.IsHalted) = (0, false);
                return RefusesClear ? null : [];
            default:
                return OnRequest?.Invoke(setup, data);
        }
    }
}

internal sealed class SimulatedEndpoint(int packetBytes)
{
    public int PacketBytes { get; } = packetBytes;

    /// <summary>One transfer's worth each; while there is none, whoever asks waits.</summary>
    public Queue<byte[]> ToSend { get; } = [];

    /// <summary>Instead: asked each time, for a device that says the same until it is told to stop.</summary>
    public Func<byte[]?>? Source { get; set; }

    public byte[]? Next() => Source is null ? ToSend.TryDequeue(out var next) ? next : null : Source();

    public List<byte[]> Received { get; } = [];

    /// <summary>Instead of <see cref="Received"/>: whether it takes them; it may halt the endpoint.</summary>
    public Func<byte[], bool>? Sink { get; set; }

    /// <summary>Refuses everything until it is cleared.</summary>
    public bool IsHalted { get; set; }

    /// <summary>The next transfer gets no proper answer.</summary>
    public bool FailsOnce { get; set; }

    /// <summary>Takes nothing for now.</summary>
    public bool IsSilent { get; set; }

    /// <summary>The transfers since it was last told to start afresh.</summary>
    public int Sequence { get; set; }
}
