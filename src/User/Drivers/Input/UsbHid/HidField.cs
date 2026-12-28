#nullable enable
using System;
namespace DotKernel.Drivers.Usb.Hid
{
    /// <summary>Controls of the same kind that follow each other in a report (#83; HID 1.11 §6.2.2.5).</summary>
    internal sealed class HidField
    {
        private readonly HidUsageRange[] _usages;

        public HidField(byte report, int bitAt, int bits, int count, HidUsageRange[] usages)
        {
            Report = report;
            BitAt = bitAt;
            Bits = bits;
            Count = count;
            _usages = usages;
        }

        /// <summary>The id of its report; 0 when the device has only one.</summary>
        public byte Report { get; }

        /// <summary>Where the first is, from the report's start with its id.</summary>
        public int BitAt { get; }

        /// <summary>How many each has: 1 to 32.</summary>
        public int Bits { get; }

        public int Count { get; }

        /// <summary>Each says which of the usages is on, and not how its own is.</summary>
        public bool IsArray { get; set; }

        public bool IsRelative { get; set; }

        public long Minimum { get; set; }

        public long Maximum { get; set; }

        /// <summary>The usage that a value of an array names, counted from its minimum; 0 when there is none.</summary>
        public uint Named(long index)
        {
            foreach (var range in _usages)
            {
                if (index < range.Count)
                    return range.First + (uint)index;
                index -= range.Count;
            }

            return 0;
        }

        /// <summary>The usage of the control at <paramref name="index"/>: the last is for all that are left (§6.2.2.8).</summary>
        public uint Of(int index)
        {
            var usage = Named(index);
            return usage != 0 || _usages.Length == 0 ? usage : _usages[_usages.Length - 1].Last;
        }

        /// <summary>The value at <paramref name="index"/>, with its sign when it can have one. The report is long enough.</summary>
        public long Read(ReadOnlySpan<byte> report, int index)
        {
            ulong value = 0;
            var at = BitAt + index * Bits;
            for (var i = 0; i < Bits; i++, at++)
                value |= (ulong)(report[at / 8] >> at % 8 & 1) << i;
            return Minimum < 0 && (value >> Bits - 1 & 1) != 0 ? (long)value - (1L << Bits) : (long)value;
        }

        public bool Allows(long value) => value >= Minimum && value <= Maximum;
    }
}
