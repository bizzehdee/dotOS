using DotKernel.Abi;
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
    internal sealed unsafe class MemoryObject : KernelObject
    {
        public const ulong MaxPages = 65_536;
        private const ulong PageBytes = UserRange.PageBytes;

        private readonly PhysAddr[] _frames;
        private SpinLock _lock;
        private AddressSpace _mappedIn;
        private ulong _mappedAt;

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

        public ulong Pages { get; }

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

        // The space's list of the objects mapped in it, and where this one starts there: under that space's lock.
        internal MemoryObject SpaceNext;
        internal ulong SpaceAt;

        /// <summary><paramref name="pages"/> zeroed frames for process <paramref name="owner"/>, or null when they cannot all be had.</summary>
        [KernelAllocates]
        public static MemoryObject TryCreate(uint owner, ulong pages)
        {
            var created = new MemoryObject(owner, pages);
            for (ulong i = 0; i < pages; i++)
            {
                if (!PhysicalMemory.TryAllocateFor(FrameOwner.Process(owner), out created._frames[i]))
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
        /// Maps every page at <paramref name="address"/> in <paramref name="space"/>; refused when it is mapped already. In
        /// another process's space (#115) its frames pass to that process, which then owns them alone (P4).
        /// </summary>
        public Status Map(AddressSpace space, ulong address, PageFlags flags)
        {
            var state = SpinLock.Acquire(ref _lock);
            var stale = _mappedIn;
            if (stale != null && !stale.IsDestroyed)
            {
                SpinLock.Release(ref _lock, state);
                return Status.InvalidArgument;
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
                }

                space.AddReference();
                _mappedIn = space;
                _mappedAt = address;
            }

            SpinLock.Release(ref _lock, state);
            stale?.Release();
            return result == MapResult.Mapped ? Status.Ok
                : result == MapResult.WriteAndExecute ? Status.InvalidArgument
                : Status.InvalidAddress;
        }

        /// <summary>Unmaps it, returning once no CPU can reach its frames through the mapping. No lock may be held.</summary>
        public void Unmap()
        {
            var state = SpinLock.Acquire(ref _lock);
            var space = _mappedIn;
            var at = _mappedAt;
            _mappedIn = null;
            _mappedAt = 0;
            SpinLock.Release(ref _lock, state);
            if (space == null)
                return;
            space.UnmapFrames(new VirtAddr(at), Pages, this);
            space.Release();
        }

        /// <summary>Maps it again where it is, with <paramref name="flags"/>; refused when it is not mapped.</summary>
        public Status Protect(PageFlags flags)
        {
            if ((flags & (PageFlags.Write | PageFlags.Execute)) == (PageFlags.Write | PageFlags.Execute))
                return Status.InvalidArgument;
            var state = SpinLock.Acquire(ref _lock);
            var space = _mappedIn;
            var at = _mappedAt;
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
        /// Hands its frames to process <paramref name="owner"/> (a transfer, #37). Only while it is not mapped; false, changing
        /// nothing, otherwise.
        /// </summary>
        public bool MoveTo(uint owner)
        {
            var state = SpinLock.Acquire(ref _lock);
            var movable = !IsMapped;
            if (movable)
            {
                for (ulong i = 0; i < Pages; i++)
                    PhysicalMemory.Reassign(_frames[i], FrameOwner.Process(Owner), FrameOwner.Process(owner));
                Owner = owner;
            }

            SpinLock.Release(ref _lock, state);
            return movable;
        }

        // The last reference, with no lock held (CapabilityTree releases after dropping its own).
        protected override void Unreferenced()
        {
            Unmap();
            FreeFrames(Pages);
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
