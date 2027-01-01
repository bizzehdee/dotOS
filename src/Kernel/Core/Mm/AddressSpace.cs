using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Debug;
using DotKernel.Core.Security;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// A user address space (#29): a root whose user half belongs to one owner, the kernel half shared with every
    /// other root, and an ASID. Its frames belong to <see cref="FrameOwner.Process"/>(<see cref="Owner"/>) and to
    /// no one else (P4); they are zeroed when allocated and again when freed. Mapped only through
    /// <see cref="MapZeroed"/>, inside the user range, never writable and executable at once, never global.
    /// Destroyed only when no CPU translates through it any more: the scheduler switches every CPU away from a
    /// user address space as soon as it runs anything else.
    /// </summary>
    internal sealed unsafe class AddressSpace : KernelObject
    {
        private const ulong PageBytes = UserRange.PageBytes;

        private static AsidPool s_asids;

        // Guards the ASID pool, and the owner the leaf callback of Destroy frees for.
        private static SpinLock s_lock;
        private static FrameOwner s_destroying;
        private static Quota s_destroyingQuota;

        // Guards this space's tables.
        private SpinLock _lock;

        private AddressSpace(PhysAddr root, int asid, uint owner, int homeNode)
        {
            HomeNode = homeNode;
            Root = root;
            Asid = asid;
            Owner = owner;
            ReturnKeyLow = KernelRandom.Next();
            ReturnKeyHigh = KernelRandom.Next();
        }

        /// <summary>What the program in it signs its return addresses with, on a CPU that can (#105). Nobody else ever sees it.</summary>
        public ulong ReturnKeyLow { get; }

        /// <inheritdoc cref="ReturnKeyLow"/>
        public ulong ReturnKeyHigh { get; }

        public override ObjectType Type => ObjectType.AddressSpace;

        // Freed once destroyed and unreferenced (#33); one never destroyed is a leak the process's death prevents (#40).
        protected override void Unreferenced()
        {
            if (IsDestroyed)
                Kernel.Free(this);
        }

        public PhysAddr Root { get; private set; }

        // The memory objects and MMIO regions mapped in it (#37, #115, #54), linked through MappedObject.SpaceNext, under _lock.
        private MappedObject _objects;

        /// <summary>
        /// Its process's quota (#38), which pays for its own pages and its page tables; null for the kernel's test spaces.
        /// It holds a reference until it is destroyed.
        /// </summary>
        public Quota Quota { get; private set; }

        public void AttachQuota(Quota quota)
        {
            quota.AddReference();
            Quota = quota;
        }

        /// <summary>Its ASID, or <see cref="AsidPool.Shared"/> when it shares ASID 0 and is flushed on every switch into it.</summary>
        public int Asid { get; }

        /// <summary>
        /// The NUMA node its memory comes from and its threads run on while there is room (#103); <see cref="MemoryNodes.None"/> on a
        /// machine with one.
        /// </summary>
        public int HomeNode { get; }

        /// <summary>The process id its frames belong to.</summary>
        public uint Owner { get; }

        /// <summary>Pages mapped now.</summary>
        public ulong MappedPages { get; private set; }

        public bool IsDestroyed => Root.Value == 0;

        /// <summary>The ASIDs in use now, for tests.</summary>
        public static int AsidsInUse
        {
            get
            {
                var state = SpinLock.Acquire(ref s_lock);
                var used = s_asids == null ? 0 : s_asids.InUse;
                SpinLock.Release(ref s_lock, state);
                return used;
            }
        }

        /// <summary>An empty address space for process <paramref name="owner"/>, or null when no frame is left for its root.</summary>
        [KernelAllocates]
        public static AddressSpace TryCreate(uint owner)
        {
            var home = HomeNodes.Take();
            var state = SpinLock.Acquire(ref s_lock);
            TableCharge.Begin(null, home);          // the root is part of its process's charge
            var hasRoot = HalMmu.TryCreateUserRoot(KernelAddressSpace.Root, out var root);
            TableCharge.End();
            if (!hasRoot)
            {
                SpinLock.Release(ref s_lock, state);
                HomeNodes.Leave(home);
                return null;
            }

            s_asids ??= new AsidPool(HalMmu.AsidCount);
            var asid = s_asids.Allocate();
            SpinLock.Release(ref s_lock, state);
            return new AddressSpace(root, asid, owner, home);
        }

        /// <summary>
        /// Maps <paramref name="pages"/> fresh zeroed frames from <paramref name="start"/>, user-accessible, with
        /// <paramref name="flags"/> (Read, Write or Execute; never Write and Execute together, never Global, write-back
        /// only). On a failure the pages mapped before it stay mapped, still this owner's: the caller destroys the
        /// space, which frees them in the safe order (their TLB entries first).
        /// </summary>
        public MapResult MapZeroed(VirtAddr start, ulong pages, PageFlags flags)
        {
            if (!UserRange.ContainsPages(start.Value, pages, HalMmu.UserLimit))
                return MapResult.NotCanonical;
            if ((flags & PageFlags.Global) != 0 || (flags & PageFlags.CacheModeMask) != PageFlags.CacheWriteBack)
                return MapResult.SizeUnsupported;

            var owner = FrameOwner.Process(Owner);
            var state = SpinLock.Acquire(ref _lock);
            TableCharge.Begin(Quota, HomeNode);
            var result = IsDestroyed ? MapResult.NotCanonical : MapResult.Mapped;
            for (ulong i = 0; i < pages && result == MapResult.Mapped; i++)
            {
                // Each page is charged before it is taken (#38) and refunded when Destroy frees it.
                if (Quota != null && !Quota.TryCharge(PageBytes, 0))
                {
                    result = MapResult.OutOfTableMemory;
                    break;
                }

                if (!PhysicalMemory.TryAllocateFor(owner, HomeNode, out var frame))
                {
                    Quota?.Refund(PageBytes, 0);
                    result = MapResult.OutOfTableMemory;
                    break;
                }

                // Never reached by any TLB when Map refuses it, so the frame can go straight back.
                result = HalMmu.Map(Root, new VirtAddr(start.Value + i * PageBytes), frame, flags | PageFlags.User, PageSize.Size4K);
                if (result == MapResult.Mapped)
                {
                    MappedPages++;
                }
                else
                {
                    PhysicalMemory.FreeOwned(frame, owner);
                    Quota?.Refund(PageBytes, 0);
                }
            }

            TableCharge.End();
            SpinLock.Release(ref _lock, state);
            return result;
        }

        /// <summary>
        /// Maps <paramref name="count"/> existing frames (a memory object's, #37) from <paramref name="start"/>, user-accessible,
        /// with <paramref name="flags"/> (never Write and Execute, never Global). A failure half-way leaves
        /// <see cref="MappedObject.SpacePages"/> pages mapped, which another thread may have used already: the caller then unmaps
        /// them, once it holds no lock (#240).
        /// </summary>
        public MapResult MapFrames(VirtAddr start, PhysAddr* frames, ulong count, PageFlags flags, MappedObject mapping)
        {
            mapping.SpacePages = 0;
            if (!UserRange.ContainsPages(start.Value, count, HalMmu.UserLimit))
                return MapResult.NotCanonical;
            if ((flags & PageFlags.Global) != 0 || (flags & PageFlags.CacheModeMask) != PageFlags.CacheWriteBack)
                return MapResult.SizeUnsupported;

            var state = SpinLock.Acquire(ref _lock);
            TableCharge.Begin(Quota, HomeNode);
            var result = IsDestroyed ? MapResult.NotCanonical : MapResult.Mapped;
            ulong mapped = 0;
            for (; mapped < count && result == MapResult.Mapped; mapped++)
                result = HalMmu.Map(Root, new VirtAddr(start.Value + mapped * PageBytes), frames[mapped], flags | PageFlags.User, PageSize.Size4K);
            Link(mapping, start.Value, result == MapResult.Mapped ? mapped : mapped == 0 ? 0 : mapped - 1);
            TableCharge.End();
            SpinLock.Release(ref _lock, state);
            return result;
        }

        /// <summary>
        /// Maps <paramref name="count"/> physically contiguous pages from <paramref name="first"/> at <paramref name="start"/> for
        /// <paramref name="mapping"/> (an MMIO region, #54), with any cache mode but never executable; the pages are never
        /// freed by this space.
        /// </summary>
        public MapResult MapContiguous(VirtAddr start, PhysAddr first, ulong count, PageFlags flags, MappedObject mapping)
        {
            mapping.SpacePages = 0;
            if (!UserRange.ContainsPages(start.Value, count, HalMmu.UserLimit))
                return MapResult.NotCanonical;
            if ((flags & (PageFlags.Global | PageFlags.Execute)) != 0)
                return MapResult.SizeUnsupported;

            var state = SpinLock.Acquire(ref _lock);
            TableCharge.Begin(Quota, HomeNode);
            var result = IsDestroyed ? MapResult.NotCanonical : MapResult.Mapped;
            ulong mapped = 0;
            for (; mapped < count && result == MapResult.Mapped; mapped++)
                result = HalMmu.Map(Root, new VirtAddr(start.Value + mapped * PageBytes), new PhysAddr(first.Value + mapped * PageBytes), flags | PageFlags.User, PageSize.Size4K);
            Link(mapping, start.Value, result == MapResult.Mapped ? mapped : mapped == 0 ? 0 : mapped - 1);
            TableCharge.End();
            SpinLock.Release(ref _lock, state);
            return result;
        }

        /// <summary>
        /// Removes the pages of <paramref name="mapping"/> without freeing their frames (#37), then drops this space's TLB entries
        /// on every CPU, so the frames are unreachable once it returns. No lock may be held.
        /// </summary>
        public void UnmapFrames(MappedObject mapping)
        {
            var state = SpinLock.Acquire(ref _lock);
            TableCharge.BeginHolding(Quota, HomeNode);
            if (Unlink(mapping))
            {
                for (ulong i = 0; i < mapping.SpacePages; i++)
                    HalMmu.Unmap(Root, new VirtAddr(mapping.SpaceAt + i * PageBytes), PageSize.Size4K);
            }

            var tables = TableCharge.EndHolding();
            SpinLock.Release(ref _lock, state);
            TlbShootdown.InvalidateAsid(Asid);
            KernelAddressSpace.FreeTables(tables);
        }

        // Under the lock: remembers a mapping of which `pages` pages are there, if any are.
        private void Link(MappedObject mapping, ulong start, ulong pages)
        {
            mapping.SpaceAt = start;
            mapping.SpacePages = pages;
            if (pages == 0)
                return;
            mapping.SpaceNext = _objects;
            _objects = mapping;
        }

        // Under the lock: takes a memory object off this space's list; false when Destroy already took it off.
        private bool Unlink(MappedObject mapping)
        {
            ref var link = ref _objects;
            while (link != null && link != mapping)
                link = ref link.SpaceNext;
            if (link == null)
                return false;
            link = mapping.SpaceNext;
            mapping.SpaceNext = null;
            return true;
        }

        // Under the lock, first in Destroy: removes every memory object's pages without freeing them. Their frames are the
        // objects' to free, whoever holds them (#115: a parent maps a memory object into its child).
        private void DetachMemoryObjects(PhysAddr root)
        {
            while (_objects != null)
            {
                var mapping = _objects;
                for (ulong i = 0; i < mapping.SpacePages; i++)
                    HalMmu.Unmap(root, new VirtAddr(mapping.SpaceAt + i * PageBytes), PageSize.Size4K);
                _objects = mapping.SpaceNext;
                mapping.SpaceNext = null;
            }
        }

        /// <summary>Where user address <paramref name="address"/> leads, and with what flags.</summary>
        public bool Translate(VirtAddr address, out PhysAddr physical, out PageFlags flags)
        {
            physical = default;
            flags = PageFlags.None;
            if (!UserRange.ContainsBytes(address.Value, 1, HalMmu.UserLimit))
                return false;
            var state = SpinLock.Acquire(ref _lock);
            var found = !IsDestroyed && HalMmu.Translate(Root, address, out physical, out flags, out _);
            SpinLock.Release(ref _lock, state);
            return found;
        }

        /// <summary>Copies <paramref name="length"/> bytes from user address <paramref name="user"/> (<see cref="UserCopy"/>).</summary>
        public Status CopyIn(ulong user, byte* destination, ulong length)
        {
            var state = SpinLock.Acquire(ref _lock);
            var pages = new Pages(Root);
            var status = IsDestroyed ? Status.InvalidAddress : UserCopy.In(ref pages, user, destination, length, HalMmu.UserLimit);
            SpinLock.Release(ref _lock, state);
            return status;
        }

        /// <summary>Copies <paramref name="length"/> bytes to user address <paramref name="user"/> (<see cref="UserCopy"/>).</summary>
        public Status CopyOut(byte* source, ulong user, ulong length)
        {
            var state = SpinLock.Acquire(ref _lock);
            var pages = new Pages(Root);
            var status = IsDestroyed ? Status.InvalidAddress : UserCopy.Out(ref pages, source, user, length, HalMmu.UserLimit);
            SpinLock.Release(ref _lock, state);
            return status;
        }

        /// <summary>
        /// For a debugger (#193): copies to any page of the process's own memory that it can read, whatever else the page allows
        /// (<see cref="UserCopy.Patch"/>). No mapping changes. <paramref name="codeChanged"/> becomes true when a page was code; the
        /// caller then has the CPUs drop what they fetched, once it holds no lock.
        /// </summary>
        public Status Patch(byte* source, ulong user, ulong length, ref bool codeChanged)
        {
            var state = SpinLock.Acquire(ref _lock);
            var pages = new Pages(Root);
            var status = IsDestroyed ? Status.InvalidAddress : UserCopy.Patch(ref pages, source, user, length, HalMmu.UserLimit, ref codeChanged);
            SpinLock.Release(ref _lock, state);
            return status;
        }

        /// <summary>
        /// For the kernel's loader only (#30): copies into this space's pages whatever their permissions, so a read-only
        /// or executable page can be filled before the space first runs. Every page must be mapped here; returns false,
        /// having written the pages before, when one is not.
        /// </summary>
        public bool Fill(ulong user, byte* source, ulong length)
        {
            var state = SpinLock.Acquire(ref _lock);
            var filled = !IsDestroyed && UserRange.ContainsBytes(user, length, HalMmu.UserLimit);
            while (filled && length != 0)
            {
                var chunk = PageBytes - (user & (PageBytes - 1));
                if (chunk > length)
                    chunk = length;
                filled = HalMmu.Translate(Root, new VirtAddr(user), out var frame, out var flags, out _) && (flags & PageFlags.User) != 0;
                if (!filled)
                    break;
                var target = (byte*)PhysicalMemory.DirectMapOffset + frame.Value;
                for (ulong i = 0; i < chunk; i++)
                    target[i] = source[i];
                user += chunk;
                source += chunk;
                length -= chunk;
            }

            SpinLock.Release(ref _lock, state);
            return filled;
        }

        /// <summary>
        /// Frees every page, table and the root, then the ASID once no CPU caches an entry tagged with it. Only once
        /// no thread runs in it. Called with no lock held: the invalidation waits for other CPUs.
        /// </summary>
        public void Destroy()
        {
            var state = SpinLock.Acquire(ref _lock);
            var root = Root;
            Root = default;
            MappedPages = 0;
            HeldTables tables = default;
            if (root.Value != 0)
            {
                TableCharge.BeginHolding(Quota, HomeNode);
                DetachMemoryObjects(root);
                tables = TableCharge.EndHolding();
            }

            SpinLock.Release(ref _lock, state);
            if (root.Value == 0)
                Panic.Now("address space destroyed twice");

            // First no CPU may hold a translation through it, then its frames and tables go back, then its ASID.
            TlbShootdown.InvalidateAsid(Asid);
            KernelAddressSpace.FreeTables(tables);
            state = SpinLock.Acquire(ref s_lock);
            s_destroying = FrameOwner.Process(Owner);
            s_destroyingQuota = Quota;
            TableCharge.Begin(Quota, HomeNode);
            HalMmu.DestroyUserHalf(root, &FreeLeaf);
            TableCharge.End();
            s_destroying = FrameOwner.Free;
            s_destroyingQuota = null;
            var released = Asid == AsidPool.Shared || s_asids.Release(Asid);
            SpinLock.Release(ref s_lock, state);
            for (var i = 0; i < HalMmu.UserRootFrames; i++)
                PhysicalMemory.Free(new PhysAddr(root.Value + (ulong)i * PageBytes));
            HomeNodes.Leave(HomeNode);
            if (!released)
                Panic.Now("an ASID was released twice");

            // Every page and table it charged is refunded; the root is part of its process's charge.
            var quota = Quota;
            Quota = null;
            quota?.Release();
        }

        // A user root's page walk for UserCopy, under the space's lock. Only for the process's own memory (#258): a page may also show
        // a device's registers or the firmware's tables, which the direct map may not hold.
        private readonly struct Pages : IUserPages
        {
            private readonly PhysAddr _root;

            public Pages(PhysAddr root) => _root = root;

            public bool Translate(ulong address, out ulong physical, out PageFlags flags)
            {
                var found = HalMmu.Translate(_root, new VirtAddr(address), out var frame, out flags, out _);
                physical = frame.Value;
                return found && PhysicalMemory.IsProcessMemory(frame);
            }

            public byte* Reach(ulong physical) => (byte*)PhysicalMemory.DirectMapOffset + physical;

            public void CodeWritten(byte* at, ulong bytes) => HalMmu.CleanInstructions((ulong)at, bytes);
        }

        // Every leaf of a user root is a 4 KiB frame its owner holds; anything else is a kernel bug.
        private static void FreeLeaf(ulong physical, ulong bytes)
        {
            if (bytes != PageBytes)
                Panic.Now("a user address space held a large page");
            PhysicalMemory.FreeOwned(new PhysAddr(physical), s_destroying);
            s_destroyingQuota?.Refund(PageBytes, 0);
        }
    }
}
