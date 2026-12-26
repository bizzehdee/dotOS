using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// What one device can reach through its IOMMU (#73): nothing until the first page is opened, then exactly the pages that are open, each
    /// under its own address. A page is closed, and the IOMMU has said so, before <see cref="TryClose"/> returns, and a page table is given
    /// back only after that. Under the lock of <see cref="Iommus"/>. Pure: compiled into the kernel and tests/Host.
    /// </summary>
    internal sealed unsafe class DmaDomain
    {
        private const ulong PageBytes = 4096;

        // Tables that the IOMMU may still read, in a chain through their first word. They are empty, and a frame's address has the low bits
        // clear, which every format takes for an entry that is not there.
        private static ulong s_retired;
        private static ulong s_directMap;

        private readonly IIommu _iommu;
        private readonly PageTableMemory _memory;
        private readonly PageTableMemory _retiring;
        private PhysAddr _root;
        private bool _isAttached;

        /// <param name="number">Nobody else's while this one lives.</param>
        [KernelAllocates]
        public DmaDomain(IIommu iommu, uint requesterId, uint number, in PageTableMemory memory)
        {
            _iommu = iommu;
            RequesterId = requesterId;
            Number = number;
            _memory = memory;
            _retiring = new PageTableMemory(memory.DirectMapOffset, memory.AllocateZeroedFrame, &Retire);
            s_directMap = memory.DirectMapOffset;
        }

        public uint RequesterId { get; }

        public uint Number { get; }

        public bool TranslatesMsis => _iommu.TranslatesMsis;

        /// <summary>
        /// Opens <paramref name="count"/> pages to the device. False, with none of them open, when there is no memory for the tables or an
        /// address is beyond what the IOMMU reaches; <paramref name="isAnswering"/> is false when it does not answer, and then nothing is sure.
        /// </summary>
        public bool TryOpen(PhysAddr first, ulong count, out bool isAnswering)
        {
            isAnswering = true;
            if (_root.Value == 0 && !_iommu.TryCreateTables(_memory, out _root))
                return false;
            for (ulong i = 0; i < count; i++)
            {
                if (_iommu.Map(_retiring, _root, new PhysAddr(first.Value + i * PageBytes), isRegisters: false) == MapResult.Mapped)
                    continue;
                isAnswering = TryClose(first, i);
                return false;
            }

            if (TryUse(out isAnswering))
                return true;
            isAnswering = isAnswering && TryClose(first, count);
            return false;
        }

        /// <summary>Opens a page that stays open as long as the domain, and may be open already: where MSIs are written to, or what the firmware reserved.</summary>
        public bool TryOpenForGood(PhysAddr page, bool isRegisters, out bool isAnswering)
        {
            isAnswering = true;
            if (_root.Value == 0 && !_iommu.TryCreateTables(_memory, out _root))
                return false;
            var result = _iommu.Map(_retiring, _root, page, isRegisters);
            if (result == MapResult.AlreadyMapped || (result == MapResult.Mapped && TryUse(out isAnswering)))
                return true;
            isAnswering = isAnswering && TryClose(page, result == MapResult.Mapped ? 1UL : 0);
            return false;
        }

        /// <summary>Closes them. False when the IOMMU does not answer: the device may still reach them.</summary>
        public bool TryClose(PhysAddr first, ulong count)
        {
            for (ulong i = 0; i < count; i++)
                _iommu.Unmap(_retiring, _root, new PhysAddr(first.Value + i * PageBytes));
            return TryFlush();
        }

        /// <summary>The device reaches nothing any more, and the tables are given back; false when the IOMMU does not answer.</summary>
        public bool TryEnd()
        {
            if (_root.Value == 0)
                return true;
            if (_isAttached)
                _iommu.Detach(RequesterId);
            if (!TryFlush())
                return false;
            _isAttached = false;
            _iommu.DestroyTables(_memory, _root);
            _root = default;
            return true;
        }

        // The device goes through the tables as they are now.
        private bool TryUse(out bool isAnswering)
        {
            isAnswering = true;
            _isAttached = _isAttached || _iommu.TryAttach(RequesterId, _root, Number);
            if (!_isAttached)
                return false;
            isAnswering = !_iommu.OpeningNeedsFlush || TryFlush();
            return isAnswering;
        }

        private bool TryFlush()
        {
            if (!_iommu.TryFlush(Number))
                return false;
            while (s_retired != 0)
            {
                var frame = s_retired;
                var word = _memory.Table(frame);
                s_retired = *word;
                *word = 0;
                _memory.FreeFrame(frame);
            }

            return true;
        }

        private static void Retire(ulong frame)
        {
            *(ulong*)(s_directMap + frame) = s_retired;
            s_retired = frame;
        }
    }
}
