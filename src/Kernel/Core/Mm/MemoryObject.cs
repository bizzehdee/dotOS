using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// A move-only memory object (#37, plan P4): zeroed frames owned by the process that holds its capability and by no one
    /// else, mapped at most once, in that process's address space. Its capability cannot be duplicated; a transfer moves it,
    /// after the sender's mapping is gone from every CPU, and hands its frames to the receiver's process. When it is
    /// released for the last time it unmaps itself and frees its frames, which are zeroed on free. <see cref="Pager"/> is
    /// the hook plan §2 reserves for user-mode pagers (#41): unused until a later API subsystem.
    /// </summary>
    internal sealed unsafe class MemoryObject : MappedObject
    {
        public const ulong MaxPages = 65_536;
        private const ulong PageBytes = UserRange.PageBytes;

        private readonly PhysAddr[] _frames;
        private Hardware.DeviceGrant _grant;        // DMA memory counted against a device's grant (#53)
        private SpinLock _lock;
        private bool _moving;                       // between two owners, being unmapped or made executable: not mappable now
        private AddressSpace _mappedIn;

        [KernelAllocates]
        private MemoryObject(uint owner, ulong pages)
        {
            Owner = owner;
            Pages = pages;
            _frames = new PhysAddr[pages];
        }

        public override ObjectType Type => ObjectType.MemoryObject;

        /// <summary>The process its frames belong to now.</summary>
        public uint Owner { get; private set; }

        public override ulong Pages { get; }

        /// <summary>The user-mode pager that would supply its pages (plan §2): reserved, always null for now.</summary>
        public Ipc.Endpoint Pager { get; }

        /// <summary>Mapped in a space that still exists; one that was destroyed under it counts as no mapping.</summary>
        public bool IsMapped
        {
            get
            {
                var space = _mappedIn;
                return space != null && !space.IsDestroyed;
            }
        }

        /// <summary><paramref name="pages"/> zeroed frames for process <paramref name="owner"/>, on <paramref name="node"/> as far as that has them (#103), or null when they cannot all be had.</summary>
        [KernelAllocates]
        public static MemoryObject TryCreate(uint owner, int node, ulong pages)
        {
            var created = new MemoryObject(owner, pages);
            for (ulong i = 0; i < pages; i++)
            {
                if (!PhysicalMemory.TryAllocateFor(FrameOwner.Process(owner), node, out created._frames[i]))
                {
                    created.FreeFrames(i);
                    Kernel.Free(created._frames);
                    Kernel.Free(created);
                    return null;
                }
            }

            return created;
        }

        /// <summary>
        /// <paramref name="pages"/> physically contiguous zeroed frames for process <paramref name="owner"/> (#54, DmaAlloc),
        /// all below 4 GiB when <paramref name="below4GiB"/>; null when no such run is free.
        /// </summary>
        [KernelAllocates]
        public static MemoryObject TryCreateContiguous(uint owner, int node, ulong pages, bool below4GiB)
        {
            if (!PhysicalMemory.TryAllocateContiguousFor(FrameOwner.Process(owner), node, pages, out var first))
                return null;
            if (below4GiB && first.Value + pages * PageBytes > Below4GiBLimit)
            {
                for (ulong i = 0; i < pages; i++)
                    PhysicalMemory.FreeOwned(new PhysAddr(first.Value + i * PageBytes), FrameOwner.Process(owner));
                return null;
            }

            var created = new MemoryObject(owner, pages) { IsContiguous = true };
            for (ulong i = 0; i < pages; i++)
                created._frames[i] = new PhysAddr(first.Value + i * PageBytes);
            return created;
        }

        private const ulong Below4GiBLimit = 1UL << 32;

        /// <summary>Its frames are one physical run (DMA memory, #54), starting at <see cref="PhysicalBase"/>.</summary>
        public bool IsContiguous { get; private set; }

        public PhysAddr PhysicalBase => _frames[0];

        /// <summary>
        /// Maps every page at <paramref name="address"/> in <paramref name="space"/>; refused when it is mapped already. In
        /// another process's space (#115) its frames pass to that process, which then owns them alone (P4).
        /// </summary>
        public Status Map(AddressSpace space, ulong address, PageFlags flags)
        {
            var state = SpinLock.Acquire(ref _lock);
            var stale = _mappedIn;
            if ((stale != null && !stale.IsDestroyed) || _moving)
            {
                SpinLock.Release(ref _lock, state);
                return Status.InvalidArgument;
            }

            if ((flags & PageFlags.Execute) != 0)
            {
                // What was written to it must be what every CPU fetches (#116). That waits for other CPUs, so without the lock:
                // meanwhile it counts as moving, so nothing maps it writable or takes it away.
                _moving = true;
                SpinLock.Release(ref _lock, state);
                InstructionCache.Synchronise(_frames);
                state = SpinLock.Acquire(ref _lock);
                _moving = false;
                stale = _mappedIn;
            }

            // Another process's space pays for it from now on, if it can (#38).
            var payer = space.Owner != Owner ? space.Quota : null;
            if (payer != null && !payer.TryCharge(ChargedBytes, 0))
            {
                SpinLock.Release(ref _lock, state);
                return Status.QuotaExceeded;
            }

            // Its last space was destroyed under it, which removed its pages: forget it.
            _mappedIn = null;
            MapResult result;
            fixed (PhysAddr* frames = _frames)
                result = space.MapFrames(new VirtAddr(address), frames, Pages, flags, this);
            if (result == MapResult.Mapped)
            {
                if (space.Owner != Owner)
                {
                    for (ulong i = 0; i < Pages; i++)
                        PhysicalMemory.Reassign(_frames[i], FrameOwner.Process(Owner), FrameOwner.Process(space.Owner));
                    Owner = space.Owner;
                    if (payer != null)
                        MoveCharge(payer);
                }

            }
            else
            {
                payer?.Refund(ChargedBytes, 0);
            }

            // Also what a failure left behind, which is then unmapped as anything else.
            if (SpacePages != 0)
            {
                space.AddReference();
                _mappedIn = space;
            }

            SpinLock.Release(ref _lock, state);
            stale?.Release();
            if (result != MapResult.Mapped)
                Unmap();
            return result == MapResult.Mapped ? Status.Ok
                : result == MapResult.OutOfTableMemory ? Status.QuotaExceeded
                : result == MapResult.WriteAndExecute ? Status.InvalidArgument
                : Status.InvalidAddress;
        }

        /// <summary>
        /// Copies <paramref name="length"/> bytes from <paramref name="source"/> into its pages from <paramref name="offset"/>,
        /// through the direct map: for the kernel to fill an object before any process holds it (the initrd Init gets, #48).
        /// False, copying nothing, when the bytes would not fit.
        /// </summary>
        public bool Write(ulong offset, byte* source, ulong length)
        {
            var size = Pages * PageBytes;
            if (offset > size || length > size - offset)
                return false;
            for (ulong done = 0; done < length;)
            {
                var at = offset + done;
                var within = at % PageBytes;
                var count = PageBytes - within < length - done ? PageBytes - within : length - done;
                var target = (byte*)PhysicalMemory.Map(_frames[at / PageBytes]) + within;
                for (ulong i = 0; i < count; i++)
                    target[i] = source[done + i];
                done += count;
            }

            return true;
        }

        /// <summary>Unmaps it, returning once no CPU can reach its frames through the mapping. No lock may be held.</summary>
        public void Unmap()
        {
            var state = SpinLock.Acquire(ref _lock);
            var space = _mappedIn;
            _mappedIn = null;
            if (space != null)
                _moving = true;         // until its pages are gone, nobody else may have it
            SpinLock.Release(ref _lock, state);
            if (space == null)
                return;
            space.UnmapFrames(this);
            state = SpinLock.Acquire(ref _lock);
            _moving = false;
            SpinLock.Release(ref _lock, state);
            space.Release();
        }

        /// <summary>Maps it again where it is, with <paramref name="flags"/>; refused when it is not mapped.</summary>
        public Status Protect(PageFlags flags)
        {
            if ((flags & (PageFlags.Write | PageFlags.Execute)) == (PageFlags.Write | PageFlags.Execute))
                return Status.InvalidArgument;
            var state = SpinLock.Acquire(ref _lock);
            var space = _mappedIn;
            var at = SpaceAt;
            SpinLock.Release(ref _lock, state);
            if (space == null)
                return Status.InvalidArgument;
            space.AddReference();
            Unmap();
            var status = Map(space, at, flags);
            space.Release();
            return status;
        }

        /// <summary>
        /// The first half of a transfer (#37, #38): only while it is not mapped, and only once <paramref name="to"/> (the
        /// receiver's quota; null for none) has accepted its charge. Until <see cref="EndMove"/> it cannot be mapped.
        /// </summary>
        public bool TryBeginMove(Quota to)
        {
            var state = SpinLock.Acquire(ref _lock);
            var ok = !IsMapped && !_moving && (to == null || to.TryCharge(ChargedBytes, 0));
            if (ok)
                _moving = true;
            SpinLock.Release(ref _lock, state);
            return ok;
        }

        /// <summary>
        /// The second half: when its capability <paramref name="moved"/>, its frames and its charge pass to process
        /// <paramref name="owner"/> and <paramref name="to"/>; otherwise the charge <paramref name="to"/> accepted is refunded.
        /// </summary>
        public void EndMove(bool moved, uint owner, Quota to)
        {
            var state = SpinLock.Acquire(ref _lock);
            if (moved)
            {
                for (ulong i = 0; i < Pages; i++)
                    PhysicalMemory.Reassign(_frames[i], FrameOwner.Process(Owner), FrameOwner.Process(owner));
                Owner = owner;
                if (to != null)
                    MoveCharge(to);
            }
            else
            {
                to?.Refund(ChargedBytes, 0);
            }

            _moving = false;
            SpinLock.Release(ref _lock, state);
        }

        // The last reference, with no lock held (CapabilityTree releases after dropping its own).
        /// <summary>Counts this memory against <paramref name="grant"/>, which has already taken its pages and opened them, until it goes (#53).</summary>
        public void AttachGrant(Hardware.DeviceGrant grant)
        {
            grant.AddReference();
            _grant = grant;
        }

        protected override void Unreferenced()
        {
            Unmap();
            _grant?.Close(PhysicalBase, Pages);         // before anybody else gets the frames (#73)
            FreeFrames(Pages);
            if (_grant != null)
            {
                _grant.ReturnPages(Pages);
                _grant.Release();
            }

            Kernel.Free(_frames);
            Kernel.Free(this);
        }

        private void FreeFrames(ulong count)
        {
            for (ulong i = 0; i < count; i++)
                PhysicalMemory.FreeOwned(_frames[i], FrameOwner.Process(Owner));
        }
    }
}
