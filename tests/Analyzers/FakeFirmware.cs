using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Tests.Analyzers;

/// <summary>An ACPI subsystem that answers a driver (#67) with what the test sets; a value that is not set does not exist.</summary>
internal sealed class FakeFirmware : IAcpiDevice
{
    private readonly Dictionary<(AcpiValue, byte), ulong> _values = [];

    /// <summary>Its answers as long as it is not Ok.</summary>
    public Status Answer { get; set; }

    /// <summary>Values whose code fails.</summary>
    public HashSet<AcpiValue> Broken { get; } = [];

    public (uint State, uint Rate, uint Charge, uint Voltage) Battery { get; set; }

    public int Described { get; private set; }

    /// <summary>What an event's method does (#69).</summary>
    public Func<byte, Status> Event { get; set; } = _ => Status.NotFound;

    public Dictionary<byte, bool> Fans { get; } = [];

    public ulong this[AcpiValue what, byte index = 0]
    {
        set => _values[(what, index)] = value;
    }

    public Status Read(AcpiValue what, byte index, out ulong value)
    {
        var isThere = _values.TryGetValue((what, index), out value);
        return Answer != Status.Ok ? Answer : isThere && Broken.Contains(what) ? Status.WrongType : isThere ? Status.Ok : Status.NotFound;
    }

    public Status BatteryStatus(out uint state, out uint rate, out uint charge, out uint voltage)
    {
        (state, rate, charge, voltage) = Battery;
        return Answer;
    }

    public Status BatteryInformation(out uint unit, out uint design, out uint full, out uint warning, out uint low, out uint cycles, out string model,
        out string type, out string maker)
    {
        Described++;
        (unit, design, full, warning, low, cycles, model, type, maker) = (0, 60_000, 50_000, 5_000, 2_000, 37, "Model", "LION", "Maker");
        return Answer;
    }

    public Status HandleEvent(byte interrupt) => Event(interrupt);

    public Status WantFans(byte level, bool on)
    {
        if (Answer == Status.Ok)
            Fans[level] = on;
        return Answer;
    }
}
