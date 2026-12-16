namespace DotKernel.Core.Mm
{
    // One 4 KiB slab: a header, then fixed-size slots from the first multiple of 16 after it. Free slots
    // form a list through their first quadword; a bitmap of used slots catches a slot given back twice,
    // and every slot given back is zeroed, so a slot taken is always zero. Each slab belongs to one cache,
    // named by its key. The page must be 4 KiB-aligned and zeroed before Initialise. Pure: compiled into
    // the kernel and into tests/Host.
    internal static unsafe class SlabPage
    {
        public const ulong PageSize = 4096;
        public const ulong Magic = 0x534C_4142_444B_0001;    // "SLABDK", version 1
        public const int MaxSlots = 256;
        public const uint FirstSlotOffset = 80;              // the header's size, a multiple of 16

        public static Header* At(ulong page) => (Header*)page;

        public static bool IsSlab(ulong page) => At(page)->Magic == Magic;

        public static uint CapacityFor(uint slotSize)
        {
            var capacity = (PageSize - FirstSlotOffset) / slotSize;
            return capacity > MaxSlots ? MaxSlots : (uint)capacity;
        }

        public static void Initialise(ulong page, ulong key, uint slotSize)
        {
            var header = At(page);
            header->Magic = Magic;
            header->Key = key;
            header->SlotSize = slotSize;
            header->Capacity = (ushort)CapacityFor(slotSize);
            header->InUse = 0;
            header->Next = 0;
            header->Previous = 0;

            // Chain every slot, lowest first; 0 ends the list (no slot sits at offset 0).
            header->FreeHead = header->Capacity == 0 ? 0 : FirstSlotOffset;
            for (uint i = 0; i < header->Capacity; i++)
            {
                var offset = FirstSlotOffset + i * slotSize;
                var next = i + 1 < header->Capacity ? offset + slotSize : 0;
                *(ulong*)(page + offset) = next;
            }
        }

        // A zeroed slot, or false when the slab is full.
        public static bool TryTake(ulong page, out ulong slot)
        {
            var header = At(page);
            slot = 0;
            if (header->FreeHead == 0)
                return false;

            var offset = header->FreeHead;
            slot = page + offset;
            header->FreeHead = (uint)*(ulong*)slot;
            *(ulong*)slot = 0;
            var index = (offset - FirstSlotOffset) / header->SlotSize;
            header->Used[index / 64] |= 1UL << (int)(index % 64);
            header->InUse++;
            return true;
        }

        public static SlabGiveResult Give(ulong page, ulong slot)
        {
            var header = At(page);
            if (slot < page + FirstSlotOffset || slot >= page + PageSize)
                return SlabGiveResult.NotASlot;
            var offset = (uint)(slot - page);
            if ((offset - FirstSlotOffset) % header->SlotSize != 0)
                return SlabGiveResult.NotASlot;
            var index = (offset - FirstSlotOffset) / header->SlotSize;
            if (index >= header->Capacity)
                return SlabGiveResult.NotASlot;
            var bit = 1UL << (int)(index % 64);
            if ((header->Used[index / 64] & bit) == 0)
                return SlabGiveResult.AlreadyFree;

            var words = (ulong*)slot;
            for (uint i = 0; i < header->SlotSize / 8; i++)
                words[i] = 0;
            *(ulong*)slot = header->FreeHead;
            header->FreeHead = offset;
            header->Used[index / 64] &= ~bit;
            header->InUse--;
            return SlabGiveResult.Freed;
        }

        // 80 bytes: the slots start right after (FirstSlotOffset; host tests check the size).
        internal struct Header
        {
            public ulong Magic;
            public ulong Key;
            public uint SlotSize;
            public ushort Capacity;
            public ushort InUse;
            public uint FreeHead;       // offset of the first free slot; 0 when full
            public ulong Next;          // at offset 32: sequential layout aligns it          // the cache's partial list
            public ulong Previous;
            public fixed ulong Used[MaxSlots / 64];
        }
    }
}
