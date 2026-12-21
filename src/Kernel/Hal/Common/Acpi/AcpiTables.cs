namespace DotKernel.Hal.Acpi
{
    // The firmware's ACPI tables, from the RSDP through the XSDT (or the RSDT before ACPI 2.0). Every
    // table is checked before it is handed out: inside the window, its length at least the header's,
    // its checksum zero, its signature the one asked for (ACPI spec, "RSDP Structure" and "System
    // Description Table Header").
    internal readonly unsafe struct AcpiTables
    {
        public const int HeaderLength = 36;

        private const int RsdpV1Length = 20;
        private const int RsdpV2Length = 36;
        private const ulong RsdpSignature = 0x2052_5450_2044_5352;     // "RSD PTR "
        private const uint XsdtSignature = 0x5444_5358;                // "XSDT"
        private const uint RsdtSignature = 0x5444_5352;                // "RSDT"

        private readonly PhysicalWindow _window;
        private readonly byte* _root;
        private readonly uint _rootLength;

        private AcpiTables(PhysicalWindow window, byte revision, bool extended, byte* root, uint rootLength)
        {
            _window = window;
            RsdpRevision = revision;
            Extended = extended;
            _root = root;
            _rootLength = rootLength;
        }

        public byte RsdpRevision { get; }

        /// <summary>Whether the root table is the XSDT (64-bit entries) rather than the RSDT.</summary>
        public bool Extended { get; }

        public int TableCount => (int)((_rootLength - HeaderLength) / EntrySize);

        private uint EntrySize => Extended ? 8u : 4u;

        public static bool TryOpen(PhysicalWindow window, ulong rsdpPhysical, out AcpiTables tables, out AcpiOpenFailure failure)
        {
            tables = default;
            if (!window.TryMap(rsdpPhysical, RsdpV1Length, out var rsdp))
            {
                failure = AcpiOpenFailure.RsdpUnreadable;
                return false;
            }

            if (LittleEndian.ReadUInt64(rsdp) != RsdpSignature || !SumsToZero(rsdp, RsdpV1Length))
            {
                failure = AcpiOpenFailure.RsdpInvalid;
                return false;
            }

            var revision = rsdp[15];
            ulong rootPhysical = LittleEndian.ReadUInt32(rsdp + 16);
            var rootSignature = RsdtSignature;
            if (revision >= 2)
            {
                if (!window.TryMap(rsdpPhysical, RsdpV2Length, out _))
                {
                    failure = AcpiOpenFailure.RsdpUnreadable;
                    return false;
                }

                var length = LittleEndian.ReadUInt32(rsdp + 20);
                if (length < RsdpV2Length || !window.TryMap(rsdpPhysical, length, out _) || !SumsToZero(rsdp, length))
                {
                    failure = AcpiOpenFailure.RsdpInvalid;
                    return false;
                }

                var xsdt = LittleEndian.ReadUInt64(rsdp + 24);
                if (xsdt != 0)
                {
                    rootPhysical = xsdt;
                    rootSignature = XsdtSignature;
                }
            }

            if (!TryMapTable(window, rootPhysical, out var root, out var rootLength, out var unreadable))
            {
                failure = unreadable ? AcpiOpenFailure.RootUnreadable : AcpiOpenFailure.RootInvalid;
                return false;
            }

            if (LittleEndian.ReadUInt32(root) != rootSignature)
            {
                failure = AcpiOpenFailure.RootInvalid;
                return false;
            }

            tables = new AcpiTables(window, revision, rootSignature == XsdtSignature, root, rootLength);
            failure = AcpiOpenFailure.None;
            return true;
        }

        /// <summary>
        /// The first valid table with <paramref name="signature"/> (its four ASCII characters as a
        /// little-endian uint). Entries that cannot be read or fail their checks are skipped.
        /// </summary>
        public bool TryFind(uint signature, out byte* table, out uint length)
        {
            for (var i = 0; i < TableCount; i++)
            {
                var entry = _root + HeaderLength + i * EntrySize;
                var physical = Extended ? LittleEndian.ReadUInt64(entry) : LittleEndian.ReadUInt32(entry);
                if (TryMapTable(_window, physical, out table, out length, out _) && LittleEndian.ReadUInt32(table) == signature)
                    return true;
            }

            table = null;
            length = 0;
            return false;
        }

        /// <summary>The root table's <paramref name="index"/>th entry, when it can be read and passes its checks (#52).</summary>
        public bool TryGetTable(int index, out byte* table, out uint length)
        {
            table = null;
            length = 0;
            if (index < 0 || index >= TableCount)
                return false;
            var entry = _root + HeaderLength + index * EntrySize;
            var physical = Extended ? LittleEndian.ReadUInt64(entry) : LittleEndian.ReadUInt32(entry);
            return TryMapTable(_window, physical, out table, out length, out _);
        }

        /// <summary>The table at <paramref name="physical"/> (the DSDT, which only the FADT names; #52), when it passes its checks.</summary>
        public bool TryMapAt(ulong physical, out byte* table, out uint length) => TryMapTable(_window, physical, out table, out length, out _);

        private static bool TryMapTable(PhysicalWindow window, ulong physical, out byte* table, out uint length, out bool unreadable)
        {
            length = 0;
            unreadable = true;
            if (!window.TryMap(physical, HeaderLength, out table))
                return false;

            length = LittleEndian.ReadUInt32(table + 4);
            if (length >= HeaderLength && !window.TryMap(physical, length, out _))
                return false;

            unreadable = false;
            return length >= HeaderLength && SumsToZero(table, length);
        }

        private static bool SumsToZero(byte* bytes, uint length)
        {
            byte sum = 0;
            for (uint i = 0; i < length; i++)
                sum += bytes[i];
            return sum == 0;
        }
    }
}
