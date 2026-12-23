using System.Buffers.Binary;
using System.Text;
using DotKernel.AcpiSubsystem;
using DotKernel.Drivers;
using DotKernel.Drivers.DtPlatform;
using DotKernel.Drivers.Pci;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The bus drivers' pure parts (#52): the ACPI table reader over the kernel's copy format, the flattened device tree
/// reader and what DtPlatform reports from it, and PCI enumeration with BAR sizing over a simulated ECAM window.
/// </summary>
public sealed class BusDriverTests
{
    [Fact]
    public void TheAcpiCopyGivesTheMcfgWindows()
    {
        var mcfg = Table("MCFG", 44 + 2 * 16, t =>
        {
            BinaryPrimitives.WriteUInt64LittleEndian(t.AsSpan(44), 0xB000_0000);
            t[52] = 0; t[54] = 0; t[55] = 0xFF;
            BinaryPrimitives.WriteUInt64LittleEndian(t.AsSpan(60), 0xC000_0000);
            t[68] = 1; t[70] = 0x10; t[71] = 0x1F;
        });
        var reader = AcpiTableReader.Open(Copy(Table("FACP", 120, _ => { }), mcfg))!;

        var windows = reader.EcamWindows();
        Assert.Equal(2, windows.Length);
        Assert.Equal((0xB000_0000UL, (ushort)0, (byte)0, (byte)0xFF), (windows[0].BaseAddress, windows[0].Segment, windows[0].FirstBus, windows[0].LastBus));
        Assert.Equal((0xC000_0000UL, (ushort)1, (byte)0x10, (byte)0x1F), (windows[1].BaseAddress, windows[1].Segment, windows[1].FirstBus, windows[1].LastBus));
    }

    [Fact]
    public void AMalformedAcpiCopyIsRefused()
    {
        Assert.Null(AcpiTableReader.Open(new byte[8]));
        Assert.Null(AcpiTableReader.Open(Encoding.ASCII.GetBytes("NOTACOPY________")));
        var reader = AcpiTableReader.Open(Copy(Table("FACP", 100, _ => { })))!;
        Assert.Empty(reader.EcamWindows());

        var copy = Copy(Table("MCFG", 60, _ => { }));
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(20), 100_000);          // a length past the copy
        Assert.Empty(AcpiTableReader.Open(copy)!.EcamWindows());
    }

    [Fact]
    public void DeviceTreeDevicesAreReportedWithTranslatedRegistersAndDecodedInterrupts()
    {
        var tree = new Fdt();
        tree.Begin("");
        tree.U32("#address-cells", 2).U32("#size-cells", 2).U32("interrupt-parent", 1);
        tree.Begin("intc@8000000").Str("compatible", "arm,gic-v3").Empty("interrupt-controller").U32("#interrupt-cells", 3).U32("phandle", 1).End();
        tree.Begin("pl011@9000000").Str("compatible", "arm,pl011", "arm,primecell").Cells("reg", 0, 0x0900_0000, 0, 0x1000).Cells("interrupts", 0, 1, 4).End();
        tree.Begin("off@1").Str("compatible", "x,off").Str("status", "disabled").End();
        tree.Begin("soc").Str("compatible", "simple-bus").U32("#address-cells", 1).U32("#size-cells", 1).Cells("ranges", 0, 0, 0x4000_0000, 0x1000_0000);
        tree.Begin("rtc@1000").Str("compatible", "google,goldfish-rtc").Cells("reg", 0x1000, 0x1000).Cells("interrupts", 0, 5, 1).End();
        tree.End();
        tree.Begin("pcie@10000000").Str("compatible", "pci-host-ecam-generic").Cells("reg", 0, 0x4010_0000, 0, 0x1000_0000).Cells("bus-range", 0, 0xFF).End();
        tree.End();
        var reader = FdtReader.Open(tree.Build())!;
        var devices = DtDevices.Find(reader);

        Assert.Equal(["/pl011@9000000", "/soc/rtc@1000", "/pcie@10000000"], devices.Select(d => d.Path));
        var uart = devices[0];
        Assert.Equal(["dt:arm,pl011", "dt:arm,primecell"], uart.Keys);
        Assert.Equal((0x0900_0000UL, 0x1000UL), (uart.RegisterBases[0], uart.RegisterSizes[0]));
        Assert.Equal((33u, true, false), (uart.Lines[0], uart.Levels[0], uart.ActiveLows[0]));
        var rtc = devices[1];
        Assert.Equal(0x4000_1000UL, rtc.RegisterBases[0]);                        // through the simple-bus's ranges
        Assert.Equal((37u, false, false), (rtc.Lines[0], rtc.Levels[0], rtc.ActiveLows[0]));
        var host = devices[2];
        Assert.True(host.IsPciHost);
        Assert.Equal("bus:pci-host", host.Keys[0]);
        Assert.Equal((0u, 0xFFu, 0x4010_0000UL), (host.FirstBus, host.LastBus, host.RegisterBases[0]));
    }

    [Fact]
    public void AMalformedDeviceTreeIsRefused()
    {
        Assert.Null(FdtReader.Open(new byte[40]));
        var tree = new Fdt();
        tree.Begin("");
        var blob = tree.Build(closeOpenNodes: false);                             // a node never ended
        Assert.Null(FdtReader.Open(blob));
    }

    [Fact]
    public void PciFunctionsAreFoundAndTheirBarsSized()
    {
        var ecam = new FakeEcam(buses: 2);
        ecam.Add(0, 0, 0, 0x8086, 0x29C0, 0x060000, multifunction: false);
        var edu = ecam.Add(0, 3, 0, 0x1234, 0x11E8, 0x00FF00, multifunction: false);
        edu.Bar(0, 0xFEA0_0000, 1 << 20, kind: 0);                                  // 32-bit memory, 1 MiB
        var nic = ecam.Add(1, 2, 0, 0x8086, 0x10D3, 0x020000, multifunction: true);
        nic.Bar(0, 0x1_0000_0000, 1 << 17, kind: 2);                                // 64-bit memory, 128 KiB
        nic.Bar(2, 0xC000, 32, kind: 1);                                            // I/O, 32 ports
        ecam.Add(1, 2, 3, 0x8086, 0x10D4, 0x020000, multifunction: true);
        ecam.Add(1, 4, 0, 0x8086, 0x244E, 0x060400, multifunction: false, bridge: true);

        var found = PciEnumerator.Enumerate(ecam, 0, 1);
        Assert.Equal(["pci:8086:29c0", "pci:1234:11e8", "pci:8086:10d3", "pci:8086:10d4", "pci:8086:244e"], found.Select(f => f.Keys()[0]));
        var eduFunction = found[1];
        Assert.Equal((3u << 3, "pci-class:00:ff:00"), (eduFunction.RequesterId, eduFunction.Keys()[1]));
        Assert.Equal([(0, 0xFEA0_0000UL, 1UL << 20, false)], eduFunction.Bars.Select(b => (b.Index, b.Address, b.Size, b.IsIo)));
        Assert.Equal([(0, 0x1_0000_0000UL, 1UL << 17, false), (2, 0xC000UL, 32UL, true)], found[2].Bars.Select(b => (b.Index, b.Address, b.Size, b.IsIo)));
        Assert.Equal((1u << 8) | (2u << 3) | 3u, found[3].RequesterId);
        Assert.True(found[4].IsBridge);
        Assert.Empty(found[4].Bars);
        Assert.Equal(0xFEA0_0000u, ecam.Read32(edu.Offset + 0x10) & ~0xFu);             // put back after sizing
        Assert.Equal(0x0406, ecam.Read16(edu.Offset + 0x04));                           // decoding restored, its line turned off
    }

    [Fact]
    public void AnInterruptPinIsRoutedAtTheDeviceAndThenAtEachBridge()
    {
        var root = new PciFunction { Bus = 0, Device = 3, IsBridge = true, SecondaryBus = 1 };
        var next = new PciFunction { Bus = 1, Device = 2, IsBridge = true, SecondaryBus = 4 };
        var device = new PciFunction { Bus = 4, Device = 5, InterruptPin = 2 };
        var silent = new PciFunction { Bus = 4, Device = 6 };
        List<PciFunction> all = [root, next, device, silent];
        Assert.Equal([(4u, 5u, 1u), (1u, 2u, 2u), (0u, 3u, 0u)], PciEnumerator.Pins(all, device).Select(pin => (pin.Bus, pin.Device, pin.Pin)));
        Assert.Empty(PciEnumerator.Pins(all, silent));
        // Bridges that lead back to a bus passed already do not hold it up.
        next.Bus = 5;
        all.Add(new PciFunction { Bus = 4, Device = 1, IsBridge = true, SecondaryBus = 5 });
        Assert.InRange(PciEnumerator.Pins(all, device).Count, 1, all.Count);
    }

    // A table with its signature and length, filled by `fill`.
    private static byte[] Table(string signature, int length, Action<byte[]> fill)
    {
        var table = new byte[length];
        Encoding.ASCII.GetBytes(signature).CopyTo(table, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(4), (uint)length);
        fill(table);
        return table;
    }

    // The kernel's copy format (FirmwareCopies): magic, count, reserved, entries, tables 8-byte aligned.
    private static byte[] Copy(params byte[][] tables)
    {
        var header = 16 + 8 * tables.Length;
        var offsets = new int[tables.Length];
        var at = header;
        for (var i = 0; i < tables.Length; i++)
        {
            at = (at + 7) & ~7;
            offsets[i] = at;
            at += tables[i].Length;
        }

        var copy = new byte[at];
        Encoding.ASCII.GetBytes("DKACPI1\0").CopyTo(copy, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(8), (uint)tables.Length);
        for (var i = 0; i < tables.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(16 + 8 * i), (uint)offsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(20 + 8 * i), (uint)tables[i].Length);
            tables[i].CopyTo(copy, offsets[i]);
        }

        return copy;
    }

    // A flattened device tree writer: header, empty reservation map, structure and strings blocks.
    private sealed class Fdt
    {
        private readonly List<byte> _structure = [];
        private readonly List<byte> _strings = [];
        private int _open;

        public Fdt Begin(string name)
        {
            Token(1);
            _structure.AddRange(Encoding.ASCII.GetBytes(name + "\0"));
            Pad();
            _open++;
            return this;
        }

        public Fdt End()
        {
            Token(2);
            _open--;
            return this;
        }

        public Fdt U32(string name, uint value) => Cells(name, value);

        public Fdt Cells(string name, params uint[] cells)
        {
            var bytes = new byte[4 * cells.Length];
            for (var i = 0; i < cells.Length; i++)
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4 * i), cells[i]);
            return Prop(name, bytes);
        }

        public Fdt Str(string name, params string[] values) => Prop(name, Encoding.ASCII.GetBytes(string.Concat(values.Select(v => v + "\0"))));

        public Fdt Empty(string name) => Prop(name, []);

        public byte[] Build(bool closeOpenNodes = true)
        {
            while (closeOpenNodes && _open > 0)
                End();
            Token(9);
            var structureOffset = 40 + 16;
            var stringsOffset = structureOffset + _structure.Count;
            var blob = new byte[stringsOffset + _strings.Count];
            void Header(int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(at), value);
            Header(0, 0xD00DFEED);
            Header(4, (uint)blob.Length);
            Header(8, (uint)structureOffset);
            Header(12, (uint)stringsOffset);
            Header(16, 40);
            Header(20, 17);
            Header(24, 16);
            Header(32, (uint)_strings.Count);
            Header(36, (uint)_structure.Count);
            _structure.CopyTo(blob, structureOffset);
            _strings.CopyTo(blob, stringsOffset);
            return blob;
        }

        private Fdt Prop(string name, byte[] value)
        {
            Token(3);
            var length = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)value.Length);
            BinaryPrimitives.WriteUInt32BigEndian(length.AsSpan(4), (uint)_strings.Count);
            _structure.AddRange(length);
            _structure.AddRange(value);
            Pad();
            _strings.AddRange(Encoding.ASCII.GetBytes(name + "\0"));
            return this;
        }

        private void Token(uint token)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, token);
            _structure.AddRange(bytes);
        }

        private void Pad()
        {
            while (_structure.Count % 4 != 0)
                _structure.Add(0);
        }
    }

    // An ECAM window of configuration pages; a BAR written with all ones reads back its size mask, as hardware's does.
    private sealed class FakeEcam(int buses) : RegisterBlock
    {
        private readonly byte[] _space = new byte[buses << 20];
        private readonly Dictionary<ulong, (ulong Size, int Kind)> _bars = [];
        private readonly HashSet<ulong> _sizing = [];

        public override ulong Length => (ulong)_space.Length;

        public override bool IsGone => false;

        public Function Add(int bus, int device, int function, ushort vendor, ushort id, uint classCode, bool multifunction, bool bridge = false)
        {
            var offset = (ulong)bus << 20 | (ulong)device << 15 | (ulong)function << 12;
            BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset), vendor);
            BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset + 2), id);
            BinaryPrimitives.WriteUInt32LittleEndian(_space.AsSpan((int)offset + 8), classCode << 8);
            BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset + 4), 0x0006);
            _space[offset + 0x0E] = (byte)((bridge ? 1 : 0) | (multifunction ? 0x80 : 0));
            return new Function(this, offset);
        }

        public override byte Read8(ulong offset) => _space[offset];

        public override ushort Read16(ulong offset) => BinaryPrimitives.ReadUInt16LittleEndian(_space.AsSpan((int)offset));

        public override uint Read32(ulong offset)
        {
            if (_sizing.Contains(offset))
                return Mask(offset);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_space.AsSpan((int)offset));
            return value == 0 && (offset & 0xFFF) == 0 && Read16(offset) == 0 ? 0xFFFF_FFFF : value;
        }

        public override ulong Read64(ulong offset) => Read32(offset) | (ulong)Read32(offset + 4) << 32;

        public override void Write8(ulong offset, byte value) => _space[offset] = value;

        public override void Write16(ulong offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset), value);

        public override void Write32(ulong offset, uint value)
        {
            if (value == 0xFFFF_FFFF && IsBar(offset))
            {
                _sizing.Add(offset);
                return;
            }

            _sizing.Remove(offset);
            BinaryPrimitives.WriteUInt32LittleEndian(_space.AsSpan((int)offset), value);
        }

        public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();

        private bool IsBar(ulong offset) => (offset & 0xFFF) >= 0x10 && (offset & 0xFFF) < 0x28;

        // The size mask a BAR, or the upper half of a 64-bit one, reads back while sized; 0 for an unimplemented BAR.
        private uint Mask(ulong offset)
        {
            if (_bars.TryGetValue(offset, out var bar))
            {
                var low = bar.Kind == 1 ? (uint)(~(bar.Size - 1) & 0xFFFC) | 1 : (uint)(~(bar.Size - 1)) & ~0xFu | (uint)(bar.Kind << 1);
                return low;
            }

            return _bars.TryGetValue(offset - 4, out var lower) && lower.Kind == 2 ? (uint)(~(lower.Size - 1) >> 32) : 0;
        }

        public sealed class Function(FakeEcam ecam, ulong offset)
        {
            public ulong Offset => offset;

            // kind: 0 32-bit memory, 1 I/O, 2 64-bit memory.
            public void Bar(int index, ulong address, ulong size, int kind)
            {
                var at = offset + 0x10 + 4 * (ulong)index;
                ecam._bars[at] = (size, kind);
                ecam.Write32(at, kind == 1 ? (uint)address | 1 : (uint)address | (uint)(kind << 1));
                if (kind == 2)
                    ecam.Write32(at + 4, (uint)(address >> 32));
            }
        }
    }
}
