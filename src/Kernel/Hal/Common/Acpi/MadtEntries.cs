namespace DotKernel.Hal.Acpi
{
    // Walks the MADT's interrupt controller structures. An entry shorter than two bytes, or one that
    // runs past the table, ends the walk: everything after it would be misread.
    internal unsafe struct MadtEntries
    {
        private readonly byte* _end;
        private byte* _next;

        public MadtEntries(byte* start, uint length)
        {
            _next = start;
            _end = start + length;
        }

        public bool TryNext(out MadtEntry entry)
        {
            entry = default;
            if (_end - _next < 2)
                return false;

            var length = _next[1];
            if (length < 2 || length > _end - _next)
                return false;

            entry = new MadtEntry(_next[0], length, _next);
            _next += length;
            return true;
        }
    }
}
