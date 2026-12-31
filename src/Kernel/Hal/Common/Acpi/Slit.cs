namespace DotKernel.Hal.Acpi
{
    /// <summary>The System Locality Information Table (ACPICA <c>actbl3.h</c>; #103): how far each proximity domain is from each other one.</summary>
    internal readonly unsafe struct Slit
    {
        public const uint Signature = 0x5449_4C53;     // "SLIT"

        private const uint CountOffset = 36;
        private const uint EntriesOffset = 44;

        // More than any machine has, and small enough for its square to fit.
        private const ulong MaxCount = 4096;

        private readonly byte* _table;
        private readonly uint _count;

        private Slit(byte* table, uint count)
        {
            _table = table;
            _count = count;
        }

        /// <summary>False for a table that is shorter than its own count says.</summary>
        public static bool TryRead(byte* table, uint length, out Slit slit)
        {
            slit = default;
            if (length < EntriesOffset)
                return false;
            var count = LittleEndian.ReadUInt64(table + CountOffset);
            if (count > MaxCount || EntriesOffset + count * count > length)
                return false;
            slit = new Slit(table, (uint)count);
            return true;
        }

        public bool TryGetDistance(uint from, uint to, out byte distance)
        {
            distance = 0;
            if (from >= _count || to >= _count)
                return false;
            distance = _table[EntriesOffset + from * _count + to];
            return true;
        }
    }
}
