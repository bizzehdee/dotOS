#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>
    /// The pages that a controller is given (#82): its structures, the rings and the data of transfers. They are allocated several at a time,
    /// since each allocation costs one of the driver's capabilities, and used again and again. Only the controller's worker uses it.
    /// </summary>
    internal sealed class DmaPages
    {
        public const int PageBytes = 4096;

        private const int Together = 8;

        private readonly Func<int, DmaBuffer?> _allocate;
        private readonly List<DmaBuffer> _free = new List<DmaBuffer>();

        /// <param name="allocate">Memory of so many bytes from the start of a page; null when there is none.</param>
        public DmaPages(Func<int, DmaBuffer?> allocate) => _allocate = allocate;

        /// <summary>One page, with whatever was in it; null when there is no more.</summary>
        public DmaBuffer? Take()
        {
            if (_free.Count == 0 && !Add(Together) && !Add(1))
                return null;
            var page = _free[_free.Count - 1];
            _free.RemoveAt(_free.Count - 1);
            return page;
        }

        /// <summary>Only what the controller does not use any more.</summary>
        public void Give(DmaBuffer page) => _free.Add(page);

        private bool Add(int count)
        {
            var pages = _allocate(count * PageBytes);
            for (var i = count - 1; pages != null && i >= 0; i--)
                _free.Add(pages.Slice(i * PageBytes, PageBytes));
            return pages != null;
        }
    }
}
