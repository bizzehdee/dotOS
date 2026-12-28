using System.Buffers.Binary;
using System.Text;
using DotKernel.Tests.Analyzers.Usb;

namespace DotKernel.Tests.Analyzers.Net;

/// <summary>How an NCM adapter wants its blocks, and how it makes those that it sends.</summary>
public sealed record BlockRules(int MostIn = 16384, int MostOut = 16384, int Divisor = 4, int Remainder = 0, int TableAlignment = 4, int MostFrames = 0, bool IsTableFirst = false, bool HasCrc = false, int FramesInTable = 100);

/// <summary>
/// A USB network adapter (#87) of the class ECM or NCM, from CDC 1.2, ECM 1.2 and NCM 1.0. As most, it has a configuration of its maker's
/// first. Everything is called on the simulated controller's side, one call at a time.
/// </summary>
internal sealed class SimulatedUsbNet
{
    public const ulong Address = 0x5634_1200_5442;              // 42:54:00:12:34:56
    public const byte Notice = 0x81;
    public const byte In = 0x82;
    public const byte Out = 0x02;

    private readonly BlockRules? _blocks;
    private readonly List<byte> _part = [];
    private readonly int _packet;
    private readonly int _noticePacket;
    private int _setting;
    private int _sequence;
    private int _inputSize;

    /// <param name="blocks">Null for ECM.</param>
    public SimulatedUsbNet(uint speed, BlockRules? blocks = null, string address = "425400123456", int mostFrame = 1514, bool canFilter = true, int noticePacket = 16)
    {
        _blocks = blocks;
        _packet = speed switch { SimulatedUsbDevice.Full => 64, SimulatedUsbDevice.High => 512, _ => 1024 };
        _noticePacket = noticePacket;
        Device = new SimulatedUsbDevice(0x0BDA, 0x8153, speed, speed == SimulatedUsbDevice.Super ? 512 : 64)
        {
            Configuration = Configured(2, [9, 4, 0, 0, 1, 2, 2, 0xFF, 0], Endpoint(Notice, 3, noticePacket, 9), [9, 4, 1, 0, 2, 0x0A, 0, 0, 0], Endpoint(In, 2, _packet, 0), Endpoint(Out, 2, _packet, 0)),
            OnRequest = Answer,
        };
        var subclass = (byte)(blocks is null ? 6 : 0x0D);
        byte[] ethernet = [13, 0x24, 0x0F, 3, 0, 0, 0, 0, (byte)mostFrame, (byte)(mostFrame >> 8), 0, 0, 0];
        byte[] ncm = blocks is null ? [] : [6, 0x24, 0x1A, 0, 1, (byte)(canFilter ? 1 : 0)];
        Device.OtherConfigurations.Add(Configured(1, [9, 4, 0, 0, 1, 2, subclass, 0, 0], [5, 0x24, 0, 0x20, 1], [5, 0x24, 6, 0, 1], ethernet, ncm, Endpoint(Notice, 3, noticePacket, 9),
            [9, 4, 1, 0, 0, 0x0A, 0, (byte)(blocks is null ? 0 : 1), 0], [9, 4, 1, 1, 2, 0x0A, 0, (byte)(blocks is null ? 0 : 1), 0], Endpoint(In, 2, _packet, 0), Endpoint(Out, 2, _packet, 0)));
        Device.Descriptor[17] = 2;
        Device.Endpoints[Notice] = new SimulatedEndpoint(noticePacket);
        Device.Endpoints[In] = new SimulatedEndpoint(_packet);
        Device.Endpoints[Out] = new SimulatedEndpoint(_packet) { Sink = Take };
        AddressText = address;

        byte[] Endpoint(byte at, byte type, int packet, byte interval) =>
            speed == SimulatedUsbDevice.Super ? [7, 5, at, type, (byte)packet, (byte)(packet >> 8), interval, 6, 0x30, 0, 0, 0, 0] : [7, 5, at, type, (byte)packet, (byte)(packet >> 8), interval];
    }

    public SimulatedUsbDevice Device { get; }

    public string AddressText { get; }

    public bool IsUp { get; set; } = true;

    public uint BitsPerSecond { get; set; } = 100_000_000;

    /// <summary>Never says anything of its link.</summary>
    public bool IsQuiet { get; set; }

    /// <summary>What it was told to send up, or 0.</summary>
    public int Filter { get; private set; }

    public bool RefusesFilter { get; init; }

    public int Resets { get; private set; }

    public List<byte[]> Sent { get; } = [];

    public List<string> Mistakes { get; } = [];

    public void Arrive(params byte[][] frames)
    {
        var into = Device.Endpoints[In].ToSend;
        if (_setting == 0)
            return;                                             // it is off
        if (_blocks is null)
        {
            foreach (var frame in frames)
            {
                into.Enqueue(frame);
                if (frame.Length % _packet == 0)
                    into.Enqueue([]);
            }

            return;
        }

        for (var at = 0; at < frames.Length;)
        {
            var count = 1;
            while (at + count < frames.Length && 200 + (count * 40) + frames[at..(at + count + 1)].Sum(each => each.Length + _blocks.Divisor + 8) < _inputSize)
                count++;
            into.Enqueue(Block(frames[at..(at + count)]));
            at += count;
        }
    }

    public void Tell()
    {
        if (IsQuiet)
            return;
        Say([0xA1, 0x2A, 0, 0, 0, 0, 8, 0, .. BitConverter.GetBytes(BitsPerSecond), .. BitConverter.GetBytes(BitsPerSecond)]);
        Say([0xA1, 0, (byte)(IsUp ? 1 : 0), 0, 0, 0, 0, 0]);
    }

    /// <summary>A block as this one makes them, with the parts in the order that it likes.</summary>
    public byte[] Block(byte[][] frames)
    {
        var rules = _blocks!;
        var block = new byte[65536];
        var end = 12;
        var tables = frames.Chunk(rules.FramesInTable).ToArray();
        var link = 10;                                          // where the place of the next table goes
        foreach (var part in tables)
        {
            var bytes = 8 + (4 * (part.Length + 1));
            var places = new int[part.Length];
            var table = 0;
            if (rules.IsTableFirst)
                (table, end) = (end = Up(end), end + bytes);
            for (var i = 0; i < part.Length; i++)
            {
                while ((end + 14) % rules.Divisor != rules.Remainder)
                    end++;
                places[i] = end;
                part[i].CopyTo(block, end);
                end += part[i].Length + (rules.HasCrc ? 4 : 0);
            }

            if (!rules.IsTableFirst)
                (table, end) = (end = Up(end), end + bytes);
            Put(link, table);
            link = table + 6;
            Encoding.ASCII.GetBytes(rules.HasCrc ? "NCM1" : "NCM0").CopyTo(block, table);
            Put(table + 4, bytes);
            for (var i = 0; i < part.Length; i++)
            {
                Put(table + 8 + (4 * i), places[i]);
                Put(table + 10 + (4 * i), part[i].Length + (rules.HasCrc ? 4 : 0));
            }
        }

        "NCMH"u8.CopyTo(block);
        Put(4, 12);
        Put(8, end);
        return block[..end];

        int Up(int at) => (at + 3) / 4 * 4;

        void Put(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(at), (ushort)value);
    }

    private static byte[] Configured(byte value, params byte[][] parts)
    {
        var total = 9 + parts.Sum(part => part.Length);
        return [9, 2, (byte)total, (byte)(total >> 8), 2, value, 0, 0x80, 50, .. parts.SelectMany(part => part)];
    }

    // In packets of the size that it has: a full one does not end a transfer, but one is asked for at a time.
    private void Say(byte[] notice)
    {
        for (var at = 0; at < notice.Length; at += _noticePacket)
            Device.Endpoints[Notice].ToSend.Enqueue(notice[at..Math.Min(at + _noticePacket, notice.Length)]);
    }

    private byte[]? Answer(ulong setup, byte[] data)
    {
        var value = (int)(setup >> 16 & 0xFFFF);
        var index = (int)(setup >> 32 & 0xFFFF);
        switch (setup & 0xFFFF)
        {
            case 0x0680 when value == 0x300:
                return [4, 3, 9, 4];
            case 0x0680 when value == 0x303 && index == 0x409:
                return [(byte)(2 + (2 * AddressText.Length)), 3, .. Encoding.Unicode.GetBytes(AddressText)];
            case 0x0B01 when index == 1 && value is 0 or 1:
                Select(value);
                return [];
            case 0x4321 when index == 0:
                if (RefusesFilter)
                    return null;
                Filter = value;
                return [];
            case 0x80A1 when _blocks is { } rules && index == 0:
                var said = new byte[28];
                (said[0], said[2]) = (28, 1);
                BinaryPrimitives.WriteInt32LittleEndian(said.AsSpan(4), rules.MostIn);
                BinaryPrimitives.WriteInt32LittleEndian(said.AsSpan(16), rules.MostOut);
                BinaryPrimitives.WriteUInt16LittleEndian(said.AsSpan(20), (ushort)rules.Divisor);
                BinaryPrimitives.WriteUInt16LittleEndian(said.AsSpan(22), (ushort)rules.Remainder);
                BinaryPrimitives.WriteUInt16LittleEndian(said.AsSpan(24), (ushort)rules.TableAlignment);
                BinaryPrimitives.WriteUInt16LittleEndian(said.AsSpan(26), (ushort)rules.MostFrames);
                return said;
            case 0x8621 when _blocks is { } rules && index == 0 && data.Length == 4:
                _inputSize = BinaryPrimitives.ReadInt32LittleEndian(data);
                Require(_setting == 0 && _inputSize >= 2048 && _inputSize <= rules.MostIn, "a wrong size for blocks, or it is on already");
                return [];
            default:
                Mistakes.Add($"an unknown request {setup:x}");
                return null;
        }
    }

    private void Select(int setting)
    {
        _setting = setting;
        foreach (var address in (byte[])[In, Out])
            (Device.Endpoints[address].Sequence, Device.Endpoints[address].IsHalted) = (0, false);
        _part.Clear();
        if (setting == 0)
        {
            Resets++;
            Filter = _sequence = 0;
            _inputSize = _blocks?.MostIn ?? 0;
            Device.Endpoints[In].ToSend.Clear();
            Device.Endpoints[Notice].ToSend.Clear();
        }
        else
        {
            Tell();
        }
    }

    private void Require(bool isTrue, string what)
    {
        if (!isTrue)
            Mistakes.Add(what);
    }

    // A transfer: it ends with a packet that is not full, or goes on in the next.
    private bool Take(byte[] data)
    {
        Require(_setting == 1, "a frame while it is off");
        _part.AddRange(data);
        var isEnd = data.Length % _packet != 0 || data.Length == 0;
        if (!isEnd && _blocks?.MostOut != _part.Count)
            return true;
        byte[] all = [.. _part];
        _part.Clear();
        if (_blocks is null)
            Sent.Add(all);
        else
            Read(all, _blocks);
        return true;
    }

    private void Read(byte[] all, BlockRules rules)
    {
        Require(all.Length <= rules.MostOut && Word(8) == all.Length && all.AsSpan(0, 4).SequenceEqual("NCMH"u8) && Word(4) == 12 && Word(6) == _sequence++, "a wrong header");
        var table = Word(10);
        var bytes = Word(table + 4);
        Require(table % rules.TableAlignment == 0 && all.AsSpan(table, 4).SequenceEqual("NCM0"u8) && Word(table + 6) == 0 && bytes % 4 == 0 && table + bytes <= all.Length, "a wrong table");
        var count = (bytes - 12) / 4;
        Require(count > 0 && (rules.MostFrames == 0 || count <= rules.MostFrames) && Word(table + bytes - 4) == 0 && Word(table + bytes - 2) == 0, "too many frames, or a table without an end");
        for (var i = 0; i < count; i++)
        {
            var (at, length) = (Word(table + 8 + (4 * i)), Word(table + 10 + (4 * i)));
            Require((at + 14) % rules.Divisor == rules.Remainder, "a frame in the wrong place");
            Sent.Add(all[at..(at + length)]);
        }

        int Word(int at) => BinaryPrimitives.ReadUInt16LittleEndian(all.AsSpan(at));
    }
}
