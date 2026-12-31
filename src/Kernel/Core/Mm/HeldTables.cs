using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Page tables taken out of an address space that a CPU may still go through, until its TLB entries are gone (#240). The list
    /// goes through the tables: the first word holds the next one's physical address, which reads as an invalid entry in every
    /// format, since bit 0 is 0. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal unsafe struct HeldTables
    {
        private ulong _first;

        public readonly bool IsEmpty => _first == 0;

        /// <summary>Adds an empty table.</summary>
        public void Add(in PageTableMemory memory, ulong table)
        {
            *memory.Table(table) = _first;
            _first = table;
        }

        /// <summary>Gives all of them back, zeroed as they were.</summary>
        public void Free(in PageTableMemory memory)
        {
            while (_first != 0)
            {
                var table = _first;
                _first = *memory.Table(table);
                *memory.Table(table) = 0;
                memory.FreeFrame(table);
            }
        }
    }
}
