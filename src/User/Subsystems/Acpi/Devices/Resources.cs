#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>A range of ports, of memory or of bus numbers.</summary>
    internal readonly struct ResourceRange
    {
        public ResourceRange(ulong first, ulong count)
        {
            First = first;
            Count = count;
        }

        public ulong First { get; }

        public ulong Count { get; }
    }

    /// <summary>A wired interrupt as a descriptor gives it.</summary>
    internal readonly struct Interrupt
    {
        public Interrupt(uint line, bool isLevel, bool isActiveLow, bool isShared, bool isIsa)
        {
            Line = line;
            IsLevel = isLevel;
            IsActiveLow = isActiveLow;
            IsShared = isShared;
            IsIsa = isIsa;
        }

        public uint Line { get; }

        public bool IsLevel { get; }

        public bool IsActiveLow { get; }

        public bool IsShared { get; }

        /// <summary>A number of the PC's ISA interrupts, which the MADT can lead to another line (<see cref="IsaInterrupts"/>).</summary>
        public bool IsIsa { get; }
    }

    /// <summary>
    /// What a resource template (<c>_CRS</c>, <c>_PRS</c>) holds (#65; ACPI 6.x, "Resource Data Types for ACPI"). Reading ends at the
    /// first descriptor that does not fit, and keeps what came before. Address spaces count only when the device consumes
    /// them: a bridge's are for what is behind it.
    /// </summary>
    internal sealed class Resources
    {
        // Small descriptors: the type and the length in one byte.
        private const byte SmallLengthMask = 0x07;
        private const byte SmallTypeMask = 0x78;
        private const byte IrqType = 0x20;
        private const byte PortType = 0x40;
        private const byte FixedPortType = 0x48;
        private const byte EndType = 0x78;

        private const byte Large = 0x80;
        private const byte Memory24 = 0x81;
        private const byte Memory32 = 0x85;
        private const byte FixedMemory32 = 0x86;
        private const byte AddressDWord = 0x87;
        private const byte AddressWord = 0x88;
        private const byte ExtendedIrq = 0x89;
        private const byte AddressQWord = 0x8A;
        private const byte AddressExtended = 0x8B;
        private const byte GpioConnection = 0x8C;
        private const byte SerialBusConnection = 0x8E;

        private const byte MemorySpace = 0;
        private const byte PortSpace = 1;
        private const byte BusSpace = 2;

        private const int LargeHeader = 3;
        private const int AddressFields = 6;

        public List<ResourceRange> Ports { get; } = new List<ResourceRange>();

        public List<ResourceRange> Memory { get; } = new List<ResourceRange>();

        public List<ResourceRange> Buses { get; } = new List<ResourceRange>();

        public List<Interrupt> Interrupts { get; } = new List<Interrupt>();

        /// <summary>The device's GPIO pins, each as <c>pin@controller</c>. Nothing drives GPIO controllers yet.</summary>
        public List<string> Pins { get; } = new List<string>();

        /// <summary>How many connections to I2C, SPI and UART buses there are.</summary>
        public int SerialBuses { get; private set; }

        public static Resources Read(byte[] data)
        {
            var resources = new Resources();
            for (var at = 0; at < data.Length;)
            {
                var tag = data[at];
                int length;
                if ((tag & Large) == 0)
                {
                    if ((tag & SmallTypeMask) == EndType)
                        break;
                    length = 1 + (tag & SmallLengthMask);
                }
                else
                {
                    if (at + LargeHeader > data.Length)
                        break;
                    length = LargeHeader + (int)Number(data, at + 1, 2);
                }

                if (length > data.Length - at)
                    break;
                var descriptor = new byte[length];
                System.Array.Copy(data, at, descriptor, 0, length);
                if ((tag & Large) == 0)
                    resources.AddSmall(descriptor);
                else
                    resources.AddLarge(descriptor);
                at += length;
            }

            return resources;
        }

        /// <summary>A template with only <paramref name="interrupt"/>, in the form it was read from, for a link's <c>_SRS</c>.</summary>
        public static byte[] Template(Interrupt interrupt)
        {
            var line = interrupt.Line;
            return interrupt.IsIsa
                ? new byte[]
                {
                    IrqType | 3, (byte)(1 << (int)line), (byte)(1 << (int)line >> 8),
                    (byte)((interrupt.IsLevel ? 0 : 0x01) | (interrupt.IsActiveLow ? 0x08 : 0) | (interrupt.IsShared ? 0x10 : 0)), EndType | 1, 0,
                }
                : new byte[]
                {
                    ExtendedIrq, 6, 0, (byte)(0x01 | (interrupt.IsLevel ? 0 : 0x02) | (interrupt.IsActiveLow ? 0x04 : 0) | (interrupt.IsShared ? 0x08 : 0)), 1,
                    (byte)line, (byte)(line >> 8), (byte)(line >> 16), (byte)(line >> 24), EndType | 1, 0,
                };
        }

        private void AddSmall(byte[] data)
        {
            switch (data[0] & SmallTypeMask)
            {
                case IrqType when data.Length >= 3:
                    // Without flags: edge-triggered, active high, not shared.
                    var flags = data.Length > 3 ? data[3] : 0x01;
                    var mask = Number(data, 1, 2);
                    for (var line = 0; line < IsaInterrupts.Count; line++)
                    {
                        if ((mask >> line & 1) != 0)
                            Interrupts.Add(new Interrupt((uint)line, (flags & 0x01) == 0, (flags & 0x08) != 0, (flags & 0x10) != 0, isIsa: true));
                    }

                    break;
                case PortType when data.Length >= 8:
                    Add(Ports, Number(data, 2, 2), data[7]);
                    break;
                case FixedPortType when data.Length >= 4:
                    Add(Ports, Number(data, 1, 2), data[3]);
                    break;
            }
        }

        private void AddLarge(byte[] data)
        {
            switch (data[0])
            {
                case Memory24 when data.Length >= 12:
                    Add(Memory, Number(data, 4, 2) << 8, Number(data, 10, 2) << 8);
                    break;
                case Memory32 when data.Length >= 20:
                    Add(Memory, Number(data, 4, 4), Number(data, 16, 4));
                    break;
                case FixedMemory32 when data.Length >= 12:
                    Add(Memory, Number(data, 4, 4), Number(data, 8, 4));
                    break;
                case AddressWord:
                    AddSpace(data, AddressFields, 2);
                    break;
                case AddressDWord:
                    AddSpace(data, AddressFields, 4);
                    break;
                case AddressQWord:
                    AddSpace(data, AddressFields, 8);
                    break;
                case AddressExtended:
                    AddSpace(data, AddressFields + 2, 8);
                    break;
                case ExtendedIrq when data.Length >= 5:
                    for (var i = 0; i < data[4] && 9 + 4 * i <= data.Length; i++)
                    {
                        Interrupts.Add(new Interrupt((uint)Number(data, 5 + 4 * i, 4), (data[3] & 0x02) == 0, (data[3] & 0x04) != 0,
                            (data[3] & 0x08) != 0, isIsa: false));
                    }

                    break;
                case GpioConnection when data.Length >= 23:
                    AddPins(data);
                    break;
                case SerialBusConnection:
                    SerialBuses++;
                    break;
            }
        }

        // Granularity, minimum, maximum, translation and length, each `width` bytes.
        private void AddSpace(byte[] data, int fields, int width)
        {
            if (data.Length < fields + 5 * width)
                return;
            var minimum = Number(data, fields + width, width);
            var translation = Number(data, fields + 3 * width, width);
            var length = Number(data, fields + 4 * width, width);
            var isConsumed = (data[4] & 0x01) != 0;
            if (data[3] == BusSpace)
                Add(Buses, minimum, length);
            else if (isConsumed && data[3] == MemorySpace)
                Add(Memory, minimum + translation, length);
            else if (isConsumed && data[3] == PortSpace)
                Add(Ports, minimum + translation, length);
        }

        // The pins from the table's offset up to the controller's name, which ends with a zero.
        private void AddPins(byte[] data)
        {
            var pins = (int)Number(data, 14, 2);
            var name = (int)Number(data, 17, 2);
            if (pins < 23 || name <= pins || name >= data.Length)
                return;
            var end = name;
            while (end < data.Length && data[end] != 0)
                end++;
            var controller = DeviceText.Safe(data, name, end - name);
            for (var at = pins; at + 2 <= name; at += 2)
                Pins.Add(Number(data, at, 2).ToString() + "@" + controller);
        }

        private static void Add(List<ResourceRange> ranges, ulong first, ulong count)
        {
            if (count != 0 && first + count > first)
                ranges.Add(new ResourceRange(first, count));
        }

        private static ulong Number(byte[] data, int at, int bytes)
        {
            ulong value = 0;
            for (var i = bytes - 1; i >= 0; i--)
                value = value << 8 | data[at + i];
            return value;
        }
    }
}
