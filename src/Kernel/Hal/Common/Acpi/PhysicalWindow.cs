namespace DotKernel.Hal.Acpi
{
    // How ACPI parsing reaches physical memory: through the direct map, and only inside the ranges that
    // may hold ACPI tables, so a corrupt pointer in a table is refused instead of followed. Ranges are
    // (base, length) pairs; a table must lie inside one of them.
    internal readonly unsafe struct PhysicalWindow
    {
        private readonly ulong _directMapOffset;
        private readonly ulong* _ranges;
        private readonly int _rangeCount;

        public PhysicalWindow(ulong directMapOffset, ulong* ranges, int rangeCount)
        {
            _directMapOffset = directMapOffset;
            _ranges = ranges;
            _rangeCount = rangeCount;
        }

        public bool TryMap(ulong physical, ulong length, out byte* pointer)
        {
            pointer = null;
            var end = physical + length;
            if (length == 0 || end < physical)
                return false;

            for (var i = 0; i < _rangeCount; i++)
            {
                var start = _ranges[2 * i];
                var rangeEnd = start + _ranges[2 * i + 1];
                if (physical >= start && end <= rangeEnd)
                {
                    pointer = (byte*)(_directMapOffset + physical);
                    return true;
                }
            }

            return false;
        }
    }
}
