using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.EmbeddedControl;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>A machine for the interpreter's tests (#62): memory, simulated time, and a record of what the code did.</summary>
internal sealed class AmlTestHost : IAmlHost
{
    private const ulong NanosecondsPerLook = 1_000_000;

    public byte[] Memory { get; } = new byte[4096];

    /// <summary>Registers in PCI configuration space, by address; null: no access to it.</summary>
    public Dictionary<ulong, ulong>? Pci { get; set; }

    /// <summary>What Embedded Controller regions reach (#64); null: no access to them.</summary>
    public EmbeddedController? Controller { get; set; }

    public List<byte[]> Tables { get; } = [];

    public List<string> Accesses { get; } = [];

    public List<string> Notifications { get; } = [];

    public List<string> Output { get; } = [];

    public List<(AmlError Error, string Where)> Problems { get; } = [];

    /// <summary>Runs while the interpreter sleeps, once.</summary>
    public Action? WhileAsleep { get; set; }

    public int Entered { get; private set; }

    public ulong Slept { get; private set; }

    public ulong Now { get; private set; }

    // Time passes as it is looked at, so that a loop that waits for a timeout ends.
    public ulong Nanoseconds => Now += IsStopped ? 0 : NanosecondsPerLook;

    /// <summary>Looking at the time takes none.</summary>
    public bool IsStopped { get; set; }

    public void Enter() => Entered++;

    public void Leave() => Entered--;

    /// <summary>How often the firmware still has the global lock when it is asked for (#66).</summary>
    public int LockedFor { get; set; }

    public int LocksHeld { get; private set; }

    public int LocksTaken { get; private set; }

    public bool TryTakeLock()
    {
        if (LockedFor-- > 0)
            return false;
        LocksTaken++;
        LocksHeld++;
        return true;
    }

    public void GiveLock() => LocksHeld--;

    public void Sleep(uint milliseconds)
    {
        Slept += milliseconds;
        Now += milliseconds * 1_000_000UL;
        var work = WhileAsleep;
        WhileAsleep = null;
        work?.Invoke();
    }

    public void Stall(uint microseconds) => Now += microseconds * 1000UL;

    public AmlError AccessRegion(AmlRegion region, ulong at, int bytes, bool write, ref ulong value)
    {
        if (region.Space == AmlSpace.PciConfig && Pci != null)
        {
            Accesses.Add($"{(write ? "w" : "r")}{bytes}@pci:{at:X}");
            if (!write)
                value = Pci.GetValueOrDefault(at);
            return AmlError.None;
        }

        if (region.Space == AmlSpace.EmbeddedController && Controller != null)
            return Controller.Access(at, bytes, write, ref value);
        if (region.Space != AmlSpace.SystemMemory)
            return AmlError.NoHandler;
        if (at + (ulong)bytes > (ulong)Memory.Length)
            return AmlError.Refused;
        Accesses.Add($"{(write ? "w" : "r")}{bytes}@{at:X}");
        if (!write)
            value = 0;
        for (var i = 0; i < bytes; i++)
        {
            if (write)
                Memory[at + (ulong)i] = (byte)(value >> (8 * i));
            else
                value |= (ulong)Memory[at + (ulong)i] << (8 * i);
        }

        return AmlError.None;
    }

    public byte[]? FindTable(string signature, string oemId, string oemTableId) => Tables.Find(table =>
        AmlTables.Text(table, 0, 4) == signature
        && (oemId.Length == 0 || AmlTables.Text(table, 10, 6) == oemId)
        && (oemTableId.Length == 0 || AmlTables.Text(table, 16, 8) == oemTableId));

    public void Notify(AmlNode node, ulong value) => Notifications.Add($"{node} {value:X}");

    public void Fatal(byte type, uint code, ulong argument) => Output.Add($"fatal {type:X} {code:X} {argument:X}");

    public void DebugOutput(string text) => Output.Add(text);

    public void LoadProblem(AmlError error, string where) => Problems.Add((error, where));
}
