using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// One device's allowance, carved from the hardware root (#53): its PCI requester id, how many DMA pages and how many
    /// MSIs a driver holding it may have at once. With <see cref="Rights.Manage"/> it stands in for the root in DmaAlloc
    /// and MsiConfigure, for this device only, so a driver never holds the root. One grant per requester id
    /// (<see cref="HardwareRegistry"/>). Memory and MSIs made through it give their share back when they go.
    /// </summary>
    internal sealed class DeviceGrant : KernelObject
    {
        private long _pagesHeld;
        private long _msisHeld;
        private DmaDomain _domain;          // null when the device is behind no IOMMU

        [KernelAllocates]
        private DeviceGrant(uint requesterId, ulong dmaPages, ulong msis)
        {
            RequesterId = requesterId;
            DmaPages = dmaPages;
            Msis = msis;
        }

        public override ObjectType Type => ObjectType.DeviceGrant;

        public uint RequesterId { get; }

        public ulong DmaPages { get; }

        public ulong Msis { get; }

        /// <summary>A grant for <paramref name="requesterId"/>, or null when another grant holds it.</summary>
        [KernelAllocates]
        public static DeviceGrant TryCreate(uint requesterId, ulong dmaPages, ulong msis) =>
            HardwareRegistry.TryTakeDevice(requesterId) ? Confine(new DeviceGrant(requesterId, dmaPages, msis)) : null;

        // Never without its domain when it should have one: then nobody gets the grant.
        [KernelAllocates]
        private static DeviceGrant Confine(DeviceGrant grant)
        {
            grant._domain = Iommus.TryCreateDomain(grant.RequesterId, out var isConfined);
            if (!isConfined || grant._domain != null)
                return grant;
            grant.Release();
            return null;
        }

        /// <summary>Opens new DMA memory to the device (#73); false when there is no memory left to do so.</summary>
        public bool TryOpen(PhysAddr first, ulong pages) => _domain == null || Iommus.TryOpen(_domain, first, pages);

        /// <summary>Closes it. Only after this may it be anybody else's.</summary>
        public void Close(PhysAddr first, ulong pages)
        {
            if (_domain != null)
                Iommus.Close(_domain, first, pages);
        }

        /// <summary>Lets the device write its MSIs to <paramref name="address"/>.</summary>
        public bool TryOpenForMsis(ulong address) => _domain == null || Iommus.TryOpenForMsis(_domain, address);

        /// <summary>Counts <paramref name="pages"/> more DMA pages against the grant; false, counting nothing, past its allowance.</summary>
        public bool TryTakePages(ulong pages) => TryTake(ref _pagesHeld, pages, DmaPages);

        public void ReturnPages(ulong pages) => Interlocked.Add(ref _pagesHeld, -(long)pages);

        /// <summary>Counts one more MSI against the grant; false past its allowance.</summary>
        public bool TryTakeMsi() => TryTake(ref _msisHeld, 1, Msis);

        public void ReturnMsi() => Interlocked.Add(ref _msisHeld, -1);

        private static bool TryTake(ref long held, ulong count, ulong limit)
        {
            long seen;
            do
            {
                seen = HalCpu.LoadAcquire(ref held);
                if ((ulong)seen + count > limit || count > limit)
                    return false;
            }
            while (Interlocked.CompareExchange(ref held, seen + (long)count, seen) != seen);
            return true;
        }

        protected override void Unreferenced()
        {
            if (_domain != null)
                Iommus.End(_domain);
            HardwareRegistry.ReleaseDevice(RequesterId);
            Kernel.Free(this);
        }
    }
}
