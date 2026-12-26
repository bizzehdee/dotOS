namespace DotKernel.Hal.Acpi
{
    /// <summary>
    /// The DMA Remapping table (VT-d specification revision 5.20, chapter 8): which IOMMU is where, which devices are behind it, and which
    /// memory a device goes on using that the firmware set up. Structures of a type and a length, two bytes each, with lists of device scopes.
    /// Bus numbers behind bridges are the system's, so they are read from the bridges when asked for. Pure: tested on the host.
    /// </summary>
    internal readonly unsafe struct Dmar
    {
        public const uint Signature = 0x5241_4D44;     // "DMAR"

        private const uint FirstStructure = 48;
        private const uint FlagsAt = 37;
        private const byte FlagOptOut = 1 << 3;
        private const ushort TypeUnit = 0;
        private const ushort TypeReservedMemory = 1;
        private const uint UnitScopes = 16;
        private const uint ReservedMemoryScopes = 24;
        private const byte UnitTakesTheRest = 1;
        private const byte ScopeEndpoint = 1;
        private const byte ScopeBridge = 2;
        private const uint ScopePath = 6;

        private readonly byte* _table;
        private readonly uint _length;
        private readonly delegate*<uint, uint, uint> _readConfiguration;

        private Dmar(byte* table, uint length, delegate*<uint, uint, uint> readConfiguration)
        {
            _table = table;
            _length = length;
            _readConfiguration = readConfiguration;
        }

        /// <summary>The firmware asks not to use them.</summary>
        public bool IsOptedOut => _length > FlagsAt && (_table[FlagsAt] & FlagOptOut) != 0;

        /// <summary>False when a structure does not fit where it is.</summary>
        /// <param name="readConfiguration">32 bits of a function's configuration space, by requester id and offset; all ones for none.</param>
        public static bool TryRead(byte* table, uint length, delegate*<uint, uint, uint> readConfiguration, out Dmar dmar)
        {
            dmar = new Dmar(table, length, readConfiguration);
            if (length < FirstStructure)
                return false;
            uint at = FirstStructure;
            while (dmar.TryNext(ref at, out var structure, out var bytes))
            {
                var type = LittleEndian.ReadUInt16(structure);
                var scopes = type == TypeUnit ? UnitScopes : type == TypeReservedMemory ? ReservedMemoryScopes : 0;
                if (scopes != 0 && !AreScopesWhole(structure, bytes, scopes))
                    return false;
            }

            return at == length;
        }

        public bool TryGetUnit(int index, out ulong registers, out ulong registerBytes)
        {
            registers = 0;
            registerBytes = 0;
            if (!TryFind(TypeUnit, index, out var unit, out _))
                return false;
            registers = LittleEndian.ReadUInt64(unit + 8);
            registerBytes = 4096UL << (unit[5] & 15);
            return true;
        }

        /// <summary>The unit that a device of segment 0 is behind: the one that names it, or else the one that takes the rest; -1 for none.</summary>
        public int UnitOf(uint requesterId)
        {
            var rest = -1;
            for (var i = 0; TryFind(TypeUnit, i, out var unit, out var bytes); i++)
            {
                if (LittleEndian.ReadUInt16(unit + 6) != 0)
                    continue;
                if (unit[4] == UnitTakesTheRest)
                    rest = i;
                else if (IsInScope(unit, bytes, requesterId))
                    return i;
            }

            return requesterId <= 0xFFFF ? rest : -1;
        }

        /// <summary>
        /// The <paramref name="index"/>th pair of a device and a range of memory that it has to go on reaching (RMRR); false past the last.
        /// A <paramref name="last"/> below <paramref name="first"/> is a pair without meaning.
        /// </summary>
        public bool TryGetReservation(int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            for (var i = 0; TryFind(TypeReservedMemory, i, out var region, out var bytes); i++)
            {
                for (var at = ReservedMemoryScopes; at < bytes; at += region[at + 1])
                {
                    if (index-- != 0)
                        continue;
                    if (LittleEndian.ReadUInt16(region + 6) == 0 && region[at] is ScopeEndpoint or ScopeBridge && TryResolve(region + at, out requesterId))
                    {
                        first = LittleEndian.ReadUInt64(region + 8);
                        last = LittleEndian.ReadUInt64(region + 16);
                    }

                    return true;
                }
            }

            return false;
        }

        private static bool AreScopesWhole(byte* structure, uint bytes, uint at)
        {
            while (at < bytes)
            {
                if (bytes - at < ScopePath + 2 || structure[at + 1] < ScopePath + 2 || structure[at + 1] % 2 != 0 || structure[at + 1] > bytes - at)
                    return false;
                at += structure[at + 1];
            }

            return at == bytes;
        }

        private bool TryNext(ref uint at, out byte* structure, out uint bytes)
        {
            structure = _table + at;
            bytes = 0;
            if (_length - at < 4)
                return false;
            bytes = LittleEndian.ReadUInt16(structure + 2);
            if (bytes < 4 || bytes > _length - at)
                return false;
            at += bytes;
            return true;
        }

        private bool TryFind(ushort type, int index, out byte* structure, out uint bytes)
        {
            for (var at = FirstStructure; TryNext(ref at, out structure, out bytes);)
            {
                if (LittleEndian.ReadUInt16(structure) == type && index-- == 0)
                    return true;
            }

            return false;
        }

        private bool IsInScope(byte* unit, uint bytes, uint requesterId)
        {
            for (var at = UnitScopes; at < bytes; at += unit[at + 1])
            {
                var type = unit[at];
                if (type is not (ScopeEndpoint or ScopeBridge) || !TryResolve(unit + at, out var named))
                    continue;
                if (named == requesterId)
                    return true;
                if (type == ScopeBridge && TryGetBuses(named, out var secondary, out var subordinate)
                    && requesterId >> 8 >= secondary && requesterId >> 8 <= subordinate)
                    return true;
            }

            return false;
        }

        // The path starts on a bus of the root complex and goes down through bridges.
        private bool TryResolve(byte* scope, out uint requesterId)
        {
            requesterId = ((uint)scope[5] << 8) | Function(scope + ScopePath);
            for (uint at = ScopePath + 2; at < scope[1]; at += 2)
            {
                if (!TryGetBuses(requesterId, out var secondary, out _))
                    return false;
                requesterId = (secondary << 8) | Function(scope + at);
            }

            return true;
        }

        private static uint Function(byte* hop) => ((uint)(hop[0] & 31) << 3) | (uint)(hop[1] & 7);

        private bool TryGetBuses(uint bridge, out uint secondary, out uint subordinate)
        {
            const uint busNumbers = 0x18;
            const uint headerType = 0x0C;
            var header = _readConfiguration(bridge, headerType);
            var buses = _readConfiguration(bridge, busNumbers);
            secondary = (buses >> 8) & 0xFF;
            subordinate = (buses >> 16) & 0xFF;
            return header != uint.MaxValue && ((header >> 16) & 0x7F) == 1 && secondary != 0 && secondary <= subordinate;
        }
    }
}
