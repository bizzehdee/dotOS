namespace DotKernel.Hal.DeviceTree
{
    /// <summary>
    /// A PCI host's <c>iommu-map</c> (#73; devicetree specification and Linux's pci-iommu binding): entries of four cells, which are the first
    /// requester id, the IOMMU's phandle, the first id that the IOMMU sees, and how many. The IOMMU must take one cell. Pure: tested on the host.
    /// </summary>
    internal readonly unsafe struct IdMap
    {
        private const uint EntryBytes = 16;

        private readonly byte* _cells;
        private readonly uint _length;

        public IdMap(byte* cells, uint length)
        {
            _cells = cells;
            _length = length;
        }

        /// <summary>The id by which the IOMMU with <paramref name="phandle"/> knows the device; false when the device is not behind it.</summary>
        public bool TryFind(uint requesterId, uint phandle, out uint id)
        {
            for (uint at = 0; _length - at >= EntryBytes; at += EntryBytes)
            {
                var first = Cell(at);
                if (Cell(at + 4) != phandle || requesterId < first || requesterId - first >= Cell(at + 12))
                    continue;
                id = Cell(at + 8) + (requesterId - first);
                return true;
            }

            id = 0;
            return false;
        }

        /// <summary>The other way round, for a fault.</summary>
        public bool TryFindRequester(uint id, uint phandle, out uint requesterId)
        {
            for (uint at = 0; _length - at >= EntryBytes; at += EntryBytes)
            {
                var first = Cell(at + 8);
                if (Cell(at + 4) != phandle || id < first || id - first >= Cell(at + 12))
                    continue;
                requesterId = Cell(at) + (id - first);
                return true;
            }

            requesterId = 0;
            return false;
        }

        private uint Cell(uint at) => ((uint)_cells[at] << 24) | ((uint)_cells[at + 1] << 16) | ((uint)_cells[at + 2] << 8) | _cells[at + 3];
    }
}
