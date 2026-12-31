using System.Buffers.Binary;
using DotOS.Sdk.Testing;

namespace DotOS.Tests.Analyzers.Block;

public enum NvmeFault
{
    None,

    /// <summary>Takes commands and never finishes them.</summary>
    Hangs,

    /// <summary>The same for the I/O queue only.</summary>
    IoHangs,

    /// <summary>Completes a command it was not given.</summary>
    WrongCommand,

    /// <summary>Never becomes ready.</summary>
    NeverReady,

    /// <summary>Reports a fatal error instead of becoming ready.</summary>
    Fatal,

    /// <summary>Does not know the list of active namespaces, as before version 1.1.</summary>
    NoActiveList,

    /// <summary>Never finishes the command that has it save power by itself (#234).</summary>
    TransitionsHang,
}

internal sealed class SimulatedNamespace(uint id, int blocks, int shift = 9, int metadata = 0, ulong unique = 0)
{
    public uint Id { get; } = id;

    /// <summary>Its EUI64; 0 for none.</summary>
    public ulong Unique { get; } = unique;

    public int BlockBytes { get; } = 1 << shift;

    public int Shift { get; } = shift;

    public int Metadata { get; } = metadata;

    public byte[] Data { get; } = new byte[blocks << shift];

    public byte[] Durable { get; } = new byte[blocks << shift];

    public bool IsReadOnly { get; init; }

    public long BadBlock { get; set; } = -1;
}

/// <summary>
/// An NVMe controller (#70), written from the NVMe 1.4 specification and not from the driver: registers, an admin queue, I/O queues
/// made by its commands, PRPs. It acts at once, on the thread that rings a doorbell, and throws when the driver breaks a rule.
/// </summary>
internal sealed class SimulatedNvme : HostRegisterBlock
{
    private const int Stride = 8;               // not the usual 4, so a driver that ignores CAP.DSTRD is found out
    private const int DoorbellsAt = 0x1000;

    private readonly HostMemory _memory;
    private readonly HashSet<uint> _changed = [];
    private SimulatedNamespace[] _namespaces;
    private ushort? _listener;                  // the event command it holds
    private bool _notices;
    private bool _isMasked;                     // until the log is read
    private readonly Dictionary<int, Completions> _completions = [];
    private readonly Dictionary<int, Submissions> _submissions = [];

    public SimulatedNvme(HostMemory memory, params SimulatedNamespace[] namespaces) : base(DoorbellsAt + 0x1000)
    {
        _memory = memory;
        _namespaces = namespaces;
        // 32 entries, contiguous queues, 1 s to become ready, a stride of 8, the NVM command set, 4 KiB pages.
        BinaryPrimitives.WriteUInt64LittleEndian(Bytes, 31 | 1UL << 16 | 2UL << 24 | 1UL << 32 | 1UL << 37);
        BinaryPrimitives.WriteUInt32LittleEndian(Bytes[8..], 0x0001_0400);
    }

    public HostIrq Interrupt { get; } = new();

    public NvmeFault Fault { get; set; }

    /// <summary>The most a command moves, as a power of 2 in pages; 0 for no limit.</summary>
    public byte MaxTransfer { get; init; } = 5;

    /// <summary>It can say that its namespaces changed.</summary>
    public bool HasEvents { get; init; }

    public bool HasVolatileCache { get; init; } = true;

    /// <summary>Its power states: whether each takes requests, and what it takes to enter and leave it, in microseconds. None has no transitions of its own.</summary>
    public (bool TakesRequests, uint Enter, uint Leave)[] PowerStates { get; init; } = [];

    public bool RefusesTransitions { get; init; }

    /// <summary>From each state into which, and after how many milliseconds; null as after a reset.</summary>
    public (int State, uint Milliseconds)[]? Transitions { get; private set; }

    /// <summary>Commands it took from the I/O queue.</summary>
    public int IoCommands { get; private set; }

    public int Starts { get; private set; }

    /// <summary>Called when it is enabled; what changes there is never reported.</summary>
    public Action? Starting { get; set; }

    /// <summary>It was told to shut down before it was stopped.</summary>
    public bool WasShutDown { get; private set; }

    /// <summary>From now on it has these namespaces; the log names every one that is not the same object as before.</summary>
    public void Change(params SimulatedNamespace[] namespaces) => Act(() =>
    {
        _changed.UnionWith(_namespaces.Except(namespaces).Concat(namespaces.Except(_namespaces)).Select(n => n.Id));
        _namespaces = namespaces;
        Report();
    });

    /// <summary>Its serial number and model.</summary>
    public string Name { get; set; } = "one";

    /// <summary>The machine sleeps (#109): everything is forgotten, and when it wakes the controller has these namespaces.</summary>
    public void LosePower(params SimulatedNamespace[] namespaces) => Act(() =>
    {
        _namespaces = namespaces;
        BinaryPrimitives.WriteUInt32LittleEndian(Bytes[0x14..], 0);
        Configure();
        Bytes[0x24..0x38].Clear();
        Transitions = null;
    });

    /// <summary>Says that one changed without telling how, as when its use did.</summary>
    public void Touch(uint id) => Act(() =>
    {
        _changed.Add(id);
        Report();
    });

    /// <summary>Completes the event command with <paramref name="result"/>.</summary>
    public void ReportOther(uint result) => Act(() => Complete(result));

    private void Report()
    {
        if (_notices && !_isMasked && _changed.Count != 0 && _listener is not null)
        {
            _isMasked = true;
            Complete(2 | 4 << 16);
        }
    }

    private void Complete(uint result)
    {
        Require(_listener is not null, "no event command");
        var id = _listener!.Value;
        _listener = null;
        Complete(0, _submissions[0], id, 0, result);
    }

    public bool IsEnabled => (Configuration & 1) != 0;

    private uint Configuration => BinaryPrimitives.ReadUInt32LittleEndian(Bytes[0x14..]);

    /// <summary>Its function is in D3, where no register answers.</summary>
    public bool IsOff { get; set; }

    protected override void Reading(int offset, int width) => Require(!IsOff, "a register was read while it was off");

    protected override void Written(int offset, int width)
    {
        Require(!IsOff, "a register was written while it was off");
        if (offset == 0x14)
        {
            Configure();
            return;
        }

        if (offset < DoorbellsAt)
            return;
        var value = (int)BinaryPrimitives.ReadUInt32LittleEndian(Bytes[offset..]);
        var index = (offset - DoorbellsAt) / Stride;
        Require((offset - DoorbellsAt) % Stride == 0, "a write between the doorbells");
        if (index % 2 == 1)
        {
            Require(_completions.ContainsKey(index / 2) && value < _completions[index / 2].Size, "a doorbell of no completion queue");
            _completions[index / 2].Head = value;
            return;
        }

        Require(_submissions.ContainsKey(index / 2) && value < _submissions[index / 2].Size, "a doorbell of no submission queue");
        Serve(index / 2, value);
    }

    private void Configure()
    {
        ref var status = ref Bytes[0x1C];
        if ((Configuration & 1) == 0)
        {
            status = 0;
            _completions.Clear();
            _submissions.Clear();
            _listener = null;
            _notices = _isMasked = false;
            _changed.Clear();
            return;
        }

        if ((Configuration >> 14 & 3) != 0)
        {
            WasShutDown = true;
            foreach (var space in _namespaces)
                space.Data.CopyTo(space.Durable, 0);
            status = (byte)(status | 2 << 2);
            return;
        }

        if ((status & 1) != 0 || Fault == NvmeFault.NeverReady)
            return;
        if (Fault == NvmeFault.Fatal)
        {
            status = 2;
            return;
        }

        Starts++;
        Transitions = null;
        Starting?.Invoke();
        _changed.Clear();
        Require((Configuration >> 16 & 0xF) == 6 && (Configuration >> 20 & 0xF) == 4 && (Configuration >> 7 & 0xF) == 0, "the wrong entry or page sizes");
        var sizes = BinaryPrimitives.ReadUInt32LittleEndian(Bytes[0x24..]);
        _submissions[0] = new Submissions(Address(0x28), (int)(sizes & 0xFFF) + 1, 0);
        _completions[0] = new Completions(Address(0x30), (int)(sizes >> 16 & 0xFFF) + 1, true);
        status = 1;
    }

    private ulong Address(int at)
    {
        var address = BinaryPrimitives.ReadUInt64LittleEndian(Bytes[at..]);
        Require(address % 4096 == 0, "a queue that is not on a page");
        return address;
    }

    private void Serve(int queue, int tail)
    {
        var submissions = _submissions[queue];
        while (submissions.Head != tail)
        {
            var command = _memory.At(submissions.Address + (ulong)submissions.Head * 64, 64).ToArray();
            submissions.Head = (submissions.Head + 1) % submissions.Size;
            if (queue != 0)
                IoCommands++;
            if (Fault == NvmeFault.Hangs || (Fault == NvmeFault.IoHangs && queue != 0))
                continue;
            var id = BinaryPrimitives.ReadUInt16LittleEndian(command.AsSpan(2));
            if (queue == 0 && command[0] == 0x0C)
            {
                Require(_listener is null && HasEvents, "an event command too many");
                _listener = id;
                Report();
                continue;
            }

            var status = queue == 0 ? Administer(command) : Transfer(command);
            if (status == uint.MaxValue)
                continue;
            if (Fault == NvmeFault.WrongCommand && queue != 0)
                id += 100;
            Complete(queue, submissions, id, status);
        }
    }

    private void Complete(int queue, Submissions submissions, ushort id, uint status, uint result = 0)
    {
        var completions = _completions[submissions.Completions];
        Require((completions.Tail + 1) % completions.Size != completions.Head, "a full completion queue: the driver does not ring its doorbell");
        var entry = _memory.At(completions.Address + (ulong)completions.Tail * 16, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(entry, result);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)submissions.Head | (uint)queue << 16);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], id | (completions.Phase ? 1u << 16 : 0) | status << 17);
        completions.Tail++;
        if (completions.Tail == completions.Size)
        {
            completions.Tail = 0;
            completions.Phase = !completions.Phase;
        }

        if (completions.Interrupts)
            Interrupt.Raise();
    }

    private uint Administer(byte[] command)
    {
        const uint invalidField = 2;
        var data = BinaryPrimitives.ReadUInt64LittleEndian(command.AsSpan(24));
        var ten = BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(40));
        var eleven = BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(44));
        var size = (int)(ten >> 16) + 1;
        switch (command[0])
        {
            case 0x05:
                Require((ten & 0xFFFF) == 1 && size <= 32 && data % 4096 == 0 && (eleven & 1) != 0 && eleven >> 16 == 0, "a bad Create I/O Completion Queue");
                _completions[1] = new Completions(data, size, (eleven & 2) != 0);
                return 0;
            case 0x01:
                Require((ten & 0xFFFF) == 1 && size <= 32 && data % 4096 == 0 && (eleven & 1) != 0 && eleven >> 16 == 1 && _completions.ContainsKey(1),
                    "a bad Create I/O Submission Queue");
                _submissions[1] = new Submissions(data, size, 1);
                return 0;
            case 0x09:
                if ((ten & 0xFF) == 0x0B && HasEvents)
                {
                    Require(eleven == 1 << 8, "events that it does not handle");
                    _notices = true;
                    return 0;
                }

                if ((ten & 0xFF) == 0x0C && PowerStates.Length != 0)
                {
                    Require(ten == 0x0C && eleven == 1 && data % 4 == 0, "a bad Autonomous Power State Transition");
                    if (Fault == NvmeFault.TransitionsHang)
                        return uint.MaxValue;
                    if (RefusesTransitions)
                        return invalidField;
                    var table = _memory.At(data, 256).ToArray();
                    Transitions = [.. Enumerable.Range(0, 32).Select(i => BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(i * 8))).Select(entry => ((int)(entry >> 3 & 31), (uint)(entry >> 8)))];
                    for (var i = 0; i < 32; i++)
                    {
                        var (state, time) = Transitions[i];
                        Require(time == 0 ? state == 0 : i < PowerStates.Length && state < PowerStates.Length && state > i && !PowerStates[state].TakesRequests, "a transition to where it cannot go");
                    }

                    return 0;
                }

                return (ten & 0xFF) == 7 ? 0 : invalidField;
            case 0x02:
                Require(HasEvents && ten == (4 | 1023 << 16) && BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(4)) == uint.MaxValue, "a bad Get Log Page");
                var log = _memory.At(data, 4096);
                log.Clear();
                var at = 0;
                foreach (var id in _changed.Order())
                    BinaryPrimitives.WriteUInt32LittleEndian(log[(4 * at++)..], id);
                _changed.Clear();
                _isMasked = false;
                return 0;
            case 0x06:
                return Identify(ten & 0xFF, BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(4)), _memory.At(data, 4096)) ? 0 : invalidField;
            default:
                return 1;
        }
    }

    private bool Identify(uint what, uint id, Span<byte> data)
    {
        data.Clear();
        switch (what)
        {
            case 1:
                System.Text.Encoding.ASCII.GetBytes(Name).CopyTo(data[4..]);
                data[77] = MaxTransfer;
                data[93] = HasEvents ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteUInt32LittleEndian(data[516..], (uint)_namespaces.Length);
                data[525] = HasVolatileCache ? (byte)1 : (byte)0;
                data[263] = (byte)Math.Max(0, PowerStates.Length - 1);
                data[265] = PowerStates.Length == 0 ? (byte)0 : (byte)1;
                for (var i = 0; i < PowerStates.Length; i++)
                {
                    var state = data[(2048 + (i * 32))..];
                    state[3] = PowerStates[i].TakesRequests ? (byte)0 : (byte)2;
                    BinaryPrimitives.WriteUInt32LittleEndian(state[4..], PowerStates[i].Enter);
                    BinaryPrimitives.WriteUInt32LittleEndian(state[8..], PowerStates[i].Leave);
                }

                return true;
            case 2 when Fault != NvmeFault.NoActiveList:
                for (var i = 0; i < _namespaces.Length; i++)
                    BinaryPrimitives.WriteUInt32LittleEndian(data[(i * 4)..], _namespaces[i].Id);
                return true;
            case 0:
                var space = Array.Find(_namespaces, n => n.Id == id);
                if (space is null)
                    return false;
                BinaryPrimitives.WriteUInt64LittleEndian(data, (ulong)(space.Data.Length / space.BlockBytes));
                data[25] = 1;
                data[26] = 1;                           // the second format, so a driver that takes the first is found out
                data[99] = space.IsReadOnly ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteUInt64BigEndian(data[120..], space.Unique);
                BinaryPrimitives.WriteUInt32LittleEndian(data[128..], 7u << 16);
                BinaryPrimitives.WriteUInt32LittleEndian(data[132..], (uint)space.Metadata | (uint)space.Shift << 16);
                return true;
            default:
                return false;
        }
    }

    private uint Transfer(byte[] command)
    {
        const uint outOfRange = 0x80;
        const uint writeToReadOnly = 1 << 8 | 0x82;
        const uint unrecoveredRead = 2 << 8 | 0x81;
        var space = Array.Find(_namespaces, n => n.Id == BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(4)));
        if (space is null)
            return 0x0B;
        if (command[0] == 0)
        {
            space.Data.CopyTo(space.Durable, 0);
            return 0;
        }

        var block = BinaryPrimitives.ReadUInt64LittleEndian(command.AsSpan(40));
        var count = (BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(48)) & 0xFFFF) + 1;
        var bytes = (int)count * space.BlockBytes;
        if (block > (ulong)(space.Data.Length / space.BlockBytes) || count > (ulong)(space.Data.Length / space.BlockBytes) - block)
            return outOfRange;
        Require(MaxTransfer == 0 || bytes <= 4096 << MaxTransfer, "more than the controller takes at once");
        if (space.BadBlock >= (long)block && space.BadBlock < (long)(block + count))
            return unrecoveredRead;
        if (command[0] == 1 && space.IsReadOnly)
            return writeToReadOnly;
        var disk = space.Data.AsSpan((int)block * space.BlockBytes, bytes);
        for (var page = 0; page * 4096 < bytes; page++)
        {
            var piece = disk.Slice(page * 4096, Math.Min(4096, bytes - page * 4096));
            var memory = _memory.At(Page(command, page, (bytes + 4095) / 4096), piece.Length);
            if (command[0] == 1)
                memory.CopyTo(piece);
            else
                piece.CopyTo(memory);
        }

        return 0;
    }

    // PRP 1, then PRP 2 or the list it names (figure 109).
    private ulong Page(byte[] command, int page, int pages)
    {
        var second = BinaryPrimitives.ReadUInt64LittleEndian(command.AsSpan(32));
        var address = page == 0 ? BinaryPrimitives.ReadUInt64LittleEndian(command.AsSpan(24))
            : pages == 2 ? second : BinaryPrimitives.ReadUInt64LittleEndian(_memory.At(second + (ulong)(page - 1) * 8, 8));
        Require(address % 4096 == 0, "data that is not on a page");
        return address;
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition)
            throw new InvalidOperationException($"the driver gave {failure}");
    }

    private sealed class Submissions(ulong address, int size, int completions)
    {
        public ulong Address { get; } = address;

        public int Size { get; } = size;

        public int Completions { get; } = completions;

        public int Head { get; set; }
    }

    private sealed class Completions(ulong address, int size, bool interrupts)
    {
        public ulong Address { get; } = address;

        public int Size { get; } = size;

        public bool Interrupts { get; } = interrupts;

        public int Head { get; set; }

        public int Tail { get; set; }

        public bool Phase { get; set; } = true;
    }
}
