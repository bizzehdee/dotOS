using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// A range of device registers carved from the hardware root (#54): physically contiguous pages that are never RAM, the
    /// kernel's own devices or another region's (<see cref="HardwareRegistry"/>). Mapped at most once at a time, into the
    /// caller's space, as device memory (or write-combining), never executable, read-only when the firmware lists it as
    /// ACPI tables. A mapping lasts while the capability it was made through stays where it was: closing, revoking or
    /// transferring that capability unmaps the region on every CPU, so whoever revokes a driver's capability also takes
    /// its registers away. When its last capability goes it gives its range back.
    /// </summary>
    internal sealed class MmioRegion : MappedObject
    {
        private const ulong PageBytes = HardwareRules.PageBytes;

        private SpinLock _lock;
        private AddressSpace _mappedIn;
        private ulong _mappedAt;
        private Capability _mappedThrough;      // compared, never read: it may be freed (CapabilityTree.Locate)

        [KernelAllocates]
        private MmioRegion(ulong physicalBase, ulong pages, bool readOnly)
        {
            PhysicalBase = physicalBase;
            PageCount = pages;
            ReadOnly = readOnly;
        }

        public override ObjectType Type => ObjectType.MmioRegion;

        public ulong PhysicalBase { get; }

        private ulong PageCount { get; }

        public override ulong Pages => PageCount;

        /// <summary>ACPI tables: mapped read-only whatever the capability's rights.</summary>
        public bool ReadOnly { get; }

        /// <summary>A region over [base, base + pages * 4 KiB), or null when the range may not be given out (or is taken).</summary>
        [KernelAllocates]
        public static MmioRegion TryCreate(ulong physicalBase, ulong pages)
        {
            if (pages == 0 || pages >= (1UL << 32))     // CapInfo reports the pages in 32 bits
                return null;
            var verdict = HardwareRegistry.TryTakeMmio(physicalBase, pages * PageBytes);
            return verdict == MmioVerdict.Refused ? null : new MmioRegion(physicalBase, pages, verdict == MmioVerdict.ReadOnly);
        }

        /// <summary>
        /// Maps every page at <paramref name="address"/> in <paramref name="space"/>, for as long as <paramref name="through"/>
        /// stays where it is; refused while it is mapped already.
        /// </summary>
        public Status Map(AddressSpace space, ulong address, bool write, bool writeCombining, Capability through)
        {
            var flags = PageFlags.Read | (write && !ReadOnly ? PageFlags.Write : PageFlags.None)
                | (writeCombining ? PageFlags.CacheWriteCombining : PageFlags.CacheDevice);
            var state = SpinLock.Acquire(ref _lock);
            var stale = _mappedIn;
            if (stale != null && !stale.IsDestroyed)
            {
                SpinLock.Release(ref _lock, state);
                return Status.InvalidArgument;
            }

            _mappedIn = null;
            _mappedThrough = null;
            var result = space.MapContiguous(new VirtAddr(address), new PhysAddr(PhysicalBase), PageCount, flags, this);
            if (result == MapResult.Mapped)
            {
                space.AddReference();
                _mappedIn = space;
                _mappedAt = address;
                _mappedThrough = through;
            }

            SpinLock.Release(ref _lock, state);
            stale?.Release();
            return result == MapResult.Mapped ? Status.Ok
                : result == MapResult.OutOfTableMemory ? Status.QuotaExceeded
                : Status.InvalidAddress;
        }

        /// <summary>
        /// Unmaps it if it was mapped through <paramref name="through"/> (any mapping when null), returning once no CPU can
        /// reach the registers through the mapping. No lock may be held.
        /// </summary>
        public void Unmap(Capability through)
        {
            var state = SpinLock.Acquire(ref _lock);
            if (through != null && _mappedThrough != through)
            {
                SpinLock.Release(ref _lock, state);
                return;
            }

            var space = _mappedIn;
            var at = _mappedAt;
            _mappedIn = null;
            _mappedAt = 0;
            _mappedThrough = null;
            SpinLock.Release(ref _lock, state);
            if (space == null)
                return;
            space.UnmapFrames(new VirtAddr(at), PageCount, this);
            space.Release();
        }

        public override void CapabilityRemoved(Capability capability) => Unmap(capability);

        public override void CapabilityMoved(Capability capability) => Unmap(capability);

        protected override void Unreferenced()
        {
            Unmap(null);
            HardwareRegistry.ReleaseMmio(PhysicalBase);
            Kernel.Free(this);
        }
    }
}
