#nullable enable

namespace DotKernel.Drivers.AcpiPlatform
{
    /// <summary>One MCFG entry (PCI Firmware Specification 3.2, section 4.1.2): an ECAM window for a segment's buses.</summary>
    internal readonly struct EcamWindow
    {
        public EcamWindow(ulong baseAddress, ushort segment, byte firstBus, byte lastBus)
        {
            BaseAddress = baseAddress;
            Segment = segment;
            FirstBus = firstBus;
            LastBus = lastBus;
        }

        /// <summary>Where bus 0's configuration space would be: bus b's is at BaseAddress + b × 1 MiB.</summary>
        public ulong BaseAddress { get; }

        public ushort Segment { get; }

        public byte FirstBus { get; }

        public byte LastBus { get; }
    }

    /// <summary>
    /// The kernel's copy of the ACPI tables (#52): magic <c>DKACPI1\0</c>, a count, 4 reserved bytes, then an offset and a
    /// length per table, little-endian; each table whole. Reads the MCFG's windows and the FADT's IAPC_BOOT_ARCH flags
    /// (ACPI 6.5, section 5.2.9.3). Every offset is checked against the copy. Pure: tested on the host.
    /// </summary>
    internal sealed class AcpiTableReader
    {
        public const ushort LegacyDevices = 1 << 0;
        public const ushort I8042 = 1 << 1;
        public const ushort NoCmosRtc = 1 << 5;

        private const int HeaderBytes = 16;
        private const int EntryBytes = 8;
        private const int TableHeaderBytes = 36;
        private const int McfgFirstEntry = 44;
        private const int McfgEntryBytes = 16;
        private const int FadtBootArch = 109;

        private readonly byte[] _copy;
        private readonly int _count;

        private AcpiTableReader(byte[] copy, int count)
        {
            _copy = copy;
            _count = count;
        }

        /// <summary>The reader over <paramref name="copy"/>; null when it is not the kernel's format.</summary>
        public static AcpiTableReader? Open(byte[] copy)
        {
            if (copy.Length < HeaderBytes || copy[0] != 'D' || copy[1] != 'K' || copy[2] != 'A' || copy[3] != 'C' || copy[4] != 'P'
                || copy[5] != 'I' || copy[6] != '1' || copy[7] != 0)
                return null;
            var count = (int)U32(copy, 8);
            return count < 0 || (long)HeaderBytes + (long)count * EntryBytes > copy.Length ? null : new AcpiTableReader(copy, count);
        }

        /// <summary>The entries, some of which <see cref="TryGet"/> may refuse.</summary>
        public int Count => _count;

        /// <summary>Entry <paramref name="index"/>'s offset and length in the copy; false when it lies outside it.</summary>
        public bool TryGet(int index, out int offset, out int length)
        {
            var at = HeaderBytes + index * EntryBytes;
            var start = U32(_copy, at);
            var size = U32(_copy, at + 4);
            var valid = size >= TableHeaderBytes && start <= (uint)_copy.Length && size <= (uint)_copy.Length - start;
            offset = valid ? (int)start : 0;
            length = valid ? (int)size : 0;
            return valid;
        }

        /// <summary>The first table with <paramref name="signature"/>: its offset and length in the copy.</summary>
        public bool TryFind(string signature, out int offset, out int length)
        {
            for (var i = 0; i < _count; i++)
            {
                if (TryGet(i, out offset, out length) && _copy[offset] == signature[0] && _copy[offset + 1] == signature[1]
                    && _copy[offset + 2] == signature[2] && _copy[offset + 3] == signature[3])
                    return true;
            }

            offset = length = 0;
            return false;
        }

        /// <summary>The MCFG's ECAM windows; empty without one.</summary>
        public EcamWindow[] EcamWindows()
        {
            if (!TryFind("MCFG", out var offset, out var length) || length < McfgFirstEntry)
                return new EcamWindow[0];
            var windows = new EcamWindow[(length - McfgFirstEntry) / McfgEntryBytes];
            for (var i = 0; i < windows.Length; i++)
            {
                var at = offset + McfgFirstEntry + i * McfgEntryBytes;
                windows[i] = new EcamWindow(U64(_copy, at), (ushort)(_copy[at + 8] | _copy[at + 9] << 8), _copy[at + 10], _copy[at + 11]);
            }

            return windows;
        }

        /// <summary>The FADT's IAPC_BOOT_ARCH flags; false without a FADT long enough to hold them (ACPI 2.0 and later).</summary>
        public bool TryBootArchitecture(out ushort flags)
        {
            flags = 0;
            if (!TryFind("FACP", out var offset, out var length) || length < FadtBootArch + 2)
                return false;
            flags = (ushort)(_copy[offset + FadtBootArch] | _copy[offset + FadtBootArch + 1] << 8);
            return true;
        }

        private static uint U32(byte[] bytes, int at) =>
            (uint)(bytes[at] | bytes[at + 1] << 8 | bytes[at + 2] << 16 | bytes[at + 3] << 24);

        private static ulong U64(byte[] bytes, int at) => U32(bytes, at) | (ulong)U32(bytes, at + 4) << 32;
    }
}
