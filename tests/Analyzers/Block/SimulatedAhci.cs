using System.Buffers.Binary;
using System.Text;
using DotOS.Sdk.Testing;

namespace DotOS.Tests.Analyzers.Block;

internal enum AhciFault
{
    None,

    /// <summary>Takes a command and never finishes it, with the disk busy until its link is reset.</summary>
    Hangs,

    /// <summary>Says a read is done having moved half of it.</summary>
    ShortRead,

    /// <summary>Its link comes up, and it stays busy.</summary>
    NeverReady,

    /// <summary>The port's engines never stop.</summary>
    NeverStops,
}

/// <summary>What is on a port: an ATA disk, unless <see cref="Signature"/> says otherwise.</summary>
internal sealed class SimulatedAtaDisk(int blocks, int blockBytes = 512, string serial = "DK-1")
{
    public byte[] Data { get; } = new byte[blocks * blockBytes];

    public byte[] Durable { get; } = new byte[blocks * blockBytes];

    public int BlockBytes { get; } = blockBytes;

    public uint Signature { get; init; } = 0x0101;

    public bool HasLongAddresses { get; init; } = true;

    public long BadBlock { get; set; } = -1;

    public AhciFault Fault { get; set; }

    /// <summary>It was told to spin down.</summary>
    public bool IsInStandby { get; private set; }

    public void SpinDown() => IsInStandby = true;

    /// <summary>The 512 bytes of IDENTIFY DEVICE.</summary>
    public byte[] Identity()
    {
        var words = new ushort[256];
        words[83] = (ushort)(0x4000 | (HasLongAddresses ? 1 << 10 : 0));
        // Two characters to a word, the first in the high byte.
        var text = Encoding.ASCII.GetBytes(serial.PadRight(20));
        for (var i = 0; i < 10; i++)
            words[10 + i] = (ushort)(text[2 * i] << 8 | text[2 * i + 1]);
        var count = (ulong)(Data.Length / BlockBytes);
        for (var i = 0; i < 4; i++)
            words[100 + i] = (ushort)(count >> (16 * i));
        words[106] = 0x4000;
        if (BlockBytes != 512)
        {
            words[106] |= 1 << 12;
            words[117] = (ushort)(BlockBytes / 2);
        }

        var bytes = new byte[512];
        for (var i = 0; i < words.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * i), words[i]);
        return bytes;
    }
}

/// <summary>
/// An AHCI controller (#70), written from the ICH9 datasheet (§14.4) and QEMU's register names, not from the driver: the global registers, and ports with
/// their engines, link, task file and command slot 0. It acts at once, on the thread that issues a command, and throws when the
/// driver breaks a rule.
/// </summary>
internal sealed class SimulatedAhci : HostRegisterBlock
{
    private const int PortsAt = 0x100;
    private const int PortBytes = 0x80;
    private const uint TaskFileError = 1u << 30;
    private const uint PhyChanged = 1 << 22;

    private readonly HostMemory _memory;
    private readonly SimulatedAtaDisk?[] _disks;

    public SimulatedAhci(HostMemory memory, params SimulatedAtaDisk?[] disks) : base(PortsAt + disks.Length * PortBytes)
    {
        _memory = memory;
        _disks = disks;
        Capabilities = 1u << 31 | (uint)(disks.Length - 1);
        Reset();
    }

    public HostIrq Interrupt { get; } = new();

    public uint Capabilities { get; init; }

    /// <summary>The firmware holds the controller until it is asked for it.</summary>
    public bool FirmwareOwns { get; set; }

    /// <summary>Commands issued on any port.</summary>
    public int Commands { get; private set; }

    public int LinkResets { get; private set; }

    /// <summary>Called when the driver resets a port's link, before the disk answers.</summary>
    public Action? LinkIsReset { get; set; }

    public bool IsListening => (this[4] & 2) != 0;

    private uint this[int at]
    {
        get => BinaryPrimitives.ReadUInt32LittleEndian(Bytes[at..]);
        set => BinaryPrimitives.WriteUInt32LittleEndian(Bytes[at..], value);
    }

    /// <summary>Pulls the disk of <paramref name="port"/> out, and puts another in, or none.</summary>
    public void Replace(int port, SimulatedAtaDisk? disk) => Act(() =>
    {
        _disks[port] = disk;
        var at = PortsAt + port * PortBytes;
        this[at + 0x28] = disk is null ? 0u : 0x123;
        if (disk is not null)
            Greet(at, disk);
        _linkErrors[port] |= 1 << 16;
        this[at + 0x30] = _linkErrors[port];
        Raise(port, PhyChanged);
    });

    /// <summary>The machine sleeps (#109): everything is forgotten, and when it wakes <paramref name="disk"/> is on <paramref name="port"/>.</summary>
    public void LosePower(int port, SimulatedAtaDisk? disk) => Act(() =>
    {
        _disks[port] = disk;
        Reset();
    });

    /// <summary>The disk of <paramref name="port"/>, which was busy since its link came up, is ready.</summary>
    public void BecomeReady(int port) => Act(() =>
    {
        _disks[port]!.Fault = AhciFault.None;
        Greet(PortsAt + port * PortBytes, _disks[port]!);
    });

    /// <summary>The ports that the platform says disks can be taken off, a bit each.</summary>
    public uint HotPlugPorts { get; init; }

    /// <summary>The port takes commands.</summary>
    public bool IsListRunning(int port) => (this[PortsAt + port * PortBytes + 0x18] & 0x8000) != 0;

    public bool IsRunning(int port) => (this[PortsAt + port * PortBytes + 0x18] & 0xC000) != 0;

    protected override void Reading(int offset, int width)
    {
        Require(width == 4, "a register access that is not 32 bits");
        if (offset == 0x00)
            this[0] = Capabilities;
        else if (offset == 0x24)
            this[0x24] = 1;
        else if (offset == 0x28)
            this[0x28] = this[0x28] & ~1u | (FirmwareOwns ? 1u : 0);
        else if (offset >= PortsAt && (offset - PortsAt) % PortBytes == 0x10)
            this[offset] = _events[(offset - PortsAt) / PortBytes];
        else if (offset == 0x08)
            this[0x08] = _pending;
    }

    private uint _pending;
    private uint[] _events = [];
    private uint[] _linkErrors = [];

    protected override void Written(int offset, int width)
    {
        Require(width == 4, "a register access that is not 32 bits");
        var value = this[offset];
        switch (offset)
        {
            case 0x04:
                if ((value & 1) != 0)
                {
                    Require((value & 1u << 31) != 0, "a reset outside AHCI mode");
                    Reset();
                }

                return;
            case 0x08:
                // Pending again at once for a port whose own events are not cleared.
                _pending &= ~value;
                for (var i = 0; i < _disks.Length; i++)
                    _pending |= (_events[i] & this[PortsAt + i * PortBytes + 0x14]) != 0 ? 1u << i : 0;
                return;
            case 0x28:
                FirmwareOwns &= (value & 2) == 0;
                return;
            case < PortsAt:
                return;
        }

        var port = (offset - PortsAt) / PortBytes;
        var at = PortsAt + port * PortBytes;
        switch (offset - at)
        {
            case 0x00 or 0x08:
                Require((this[at + 0x18] & 0xC011) == 0, "a new address to a running engine");
                Require(value % (offset - at == 0 ? 1024u : 256u) == 0, "a list or receive area that is not aligned");
                break;
            case 0x10:
                _events[port] &= ~value;
                break;
            case 0x18:
                Command(port, at, value);
                break;
            case 0x2C:
                ControlLink(port, at, value);
                break;
            case 0x30:
                _linkErrors[port] &= ~value;
                this[offset] = _linkErrors[port];
                break;
            case 0x38 when (value & 1) != 0:
                Require((this[at + 0x18] & 1) != 0, "a command to a stopped port");
                Execute(port, at);
                break;
        }
    }

    private void Reset()
    {
        Bytes.Clear();
        _events = new uint[_disks.Length];
        _linkErrors = new uint[_disks.Length];
        _pending = 0;
        this[0x0C] = (1u << _disks.Length) - 1;
        this[0x10] = 0x0001_0301;
        for (var port = 0; port < _disks.Length; port++)
        {
            this[PortsAt + port * PortBytes + 0x20] = 0x7F;
            this[PortsAt + port * PortBytes + 0x24] = uint.MaxValue;
        }
    }

    private void Command(int port, int at, uint value)
    {
        var stuck = _disks[port]?.Fault == AhciFault.NeverStops;
        if ((value & 1) != 0)
        {
            Require((value & 0x10) != 0, "a start without a receive area");
            Require((this[at + 0x20] & 0x88) == 0, "a start while the disk is busy");
        }
        else
        {
            this[at + 0x38] = 0;
        }

        var running = ((value & 1) != 0 || (stuck && (value & 1 << 15) != 0) ? 1u << 15 : 0) | ((value & 0x10) != 0 ? 1u << 14 : 0);
        this[at + 0x18] = value & ~0xC000u | running;
        ShowHotPlug(port, at);
    }

    private void ShowHotPlug(int port, int at) => this[at + 0x18] = this[at + 0x18] & ~(1u << 18) | (HotPlugPorts >> port & 1) << 18;

    private void ControlLink(int port, int at, uint value)
    {
        if ((value & 0xF) == 1)
        {
            Require((this[at + 0x18] & 1) == 0, "a link reset of a running port");
            LinkResets++;
            this[at + 0x28] = 0;
            this[at + 0x20] = 0x7F;
            LinkIsReset?.Invoke();
            this[at + 0x28] = 0;
            return;
        }

        if (_disks[port] is not { } disk || this[at + 0x28] != 0)
            return;
        this[at + 0x28] = 0x123;
        Greet(at, disk);
        _linkErrors[port] |= 1 << 26 | 1 << 16;
        Raise(port, PhyChanged | 1);
    }

    // What a disk sends once its link is up: ready, with the diagnostic code of a reset in the error byte, unless it never is.
    private void Greet(int at, SimulatedAtaDisk disk)
    {
        this[at + 0x20] = disk.Fault == AhciFault.NeverReady ? 0x80u : 0x150;
        this[at + 0x24] = disk.Signature;
    }

    private void Execute(int port, int at)
    {
        Commands++;
        var disk = _disks[port];
        if (disk is null || disk.Fault == AhciFault.Hangs)
        {
            this[at + 0x20] = 0xD0;
            return;
        }

        var list = _memory.At(this[at] | (ulong)this[at + 4] << 32, 32);
        var header = BinaryPrimitives.ReadUInt32LittleEndian(list);
        var table = BinaryPrimitives.ReadUInt64LittleEndian(list[8..]);
        Require((header & 0x1F) == 5 && table % 128 == 0, "a bad command header");
        var fis = _memory.At(table, 20).ToArray();
        Require(fis[0] == 0x27 && fis[1] == 0x80, "no command FIS");
        var block = (long)(fis[4] | (ulong)fis[5] << 8 | (ulong)fis[6] << 16 | (ulong)fis[8] << 24 | (ulong)fis[9] << 32 | (ulong)fis[10] << 40);
        var count = fis[12] | fis[13] << 8;
        var regions = (int)(header >> 16);
        var isWrite = (header & 1 << 6) != 0;
        var ok = true;
        var moved = 0;
        switch (fis[2])
        {
            case 0xEC:
                moved = Move(table, regions, disk.Identity(), false);
                break;
            case 0xE0:
                Require(regions == 0, "a standby with data");
                disk.Data.CopyTo(disk.Durable, 0);
                disk.SpinDown();
                break;
            case 0xEA:
                Require(regions == 0, "a flush with data");
                disk.Data.CopyTo(disk.Durable, 0);
                break;
            case 0x25 or 0x35:
                Require(isWrite == (fis[2] == 0x35) && (fis[7] & 0x40) != 0, "the wrong direction, or no LBA");
                ok = block + count <= disk.Data.Length / disk.BlockBytes && !(disk.BadBlock >= block && disk.BadBlock < block + count);
                if (ok)
                    moved = Move(table, regions, disk.Data.AsSpan((int)block * disk.BlockBytes, count * disk.BlockBytes), isWrite);
                break;
            default:
                ok = false;
                break;
        }

        if (disk.Fault == AhciFault.ShortRead)
            moved /= 2;
        BinaryPrimitives.WriteUInt32LittleEndian(list[4..], (uint)moved);
        this[at + 0x20] = ok ? 0x50u : 0x4051;
        if (ok)
            this[at + 0x38] = 0;
        Raise(port, ok ? 1 : TaskFileError);
    }

    private int Move(ulong table, int regions, Span<byte> disk, bool isWrite)
    {
        Require(regions == 1, "not one region");
        var region = _memory.At(table + 0x80, 16);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(region);
        var bytes = (int)(BinaryPrimitives.ReadUInt32LittleEndian(region[12..]) & 0x3F_FFFF) + 1;
        Require(bytes == disk.Length && address % 2 == 0, "a region of another length than the command's");
        var memory = _memory.At(address, bytes);
        if (isWrite)
            memory.CopyTo(disk);
        else
            disk.CopyTo(memory);
        return bytes;
    }

    private void Raise(int port, uint events)
    {
        _events[port] |= events;
        if ((_events[port] & this[PortsAt + port * PortBytes + 0x14]) == 0)
            return;
        // An MSI goes out when a port becomes pending, not while it stays so.
        var isNew = (_pending >> port & 1) == 0;
        _pending |= 1u << port;
        if (isNew && IsListening)
            Interrupt.Raise();
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition)
            throw new InvalidOperationException($"the driver gave {failure}");
    }
}
