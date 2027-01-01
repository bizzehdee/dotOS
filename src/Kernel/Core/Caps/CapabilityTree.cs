#nullable disable
using DotOS.Abi;
using SpinLock = DotKernel.Core.Sync.SpinLock;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// The derivation tree over every capability in every process (#34): each capability made from another is its child.
    /// Closing a capability moves its children up to its parent, so revoking an ancestor still reaches them; revoking one
    /// removes all its descendants, from whatever tables hold them, before the lock is released, so none can be used
    /// afterwards (the basis of device removal, plan §8.2). One global lock guards the tree; it is taken before any
    /// table's. The walks use the parent links, never recursion, so a long chain cannot exhaust a kernel stack. A removed
    /// capability's object is released only after the lock is dropped (<see cref="ReleaseRemoved"/>): releasing a memory
    /// object can wait for other CPUs to drop TLB entries (#37), which must never happen under a spinlock. Pure: compiled
    /// into the kernel and into tests/Host.
    /// </summary>
    internal static class CapabilityTree
    {
        private static SpinLock s_lock;

        /// <summary>A new capability with no parent (an object's first): into <paramref name="table"/>, taking a reference on the object.</summary>
        [KernelAllocates]
        public static Status Grant(CapabilityTable table, KernelObject target, Rights rights, ulong badge, out ulong handle)
        {
            var capability = new Capability(target, rights, badge);
            var state = SpinLock.Acquire(ref s_lock);
            var status = table.Insert(capability, out handle);
            if (status == Status.Ok)
            {
                target.AddReference();
                target.CapabilityAdded(rights);
            }
            SpinLock.Release(ref s_lock, state);
            if (status != Status.Ok)
                Kernel.Free(capability);
            return status;
        }

        /// <summary>
        /// A new object's first capability, made a child of the capability <paramref name="parent"/> names in
        /// <paramref name="table"/> (#57): what a device grant makes (DMA memory, MSIs) goes when the grant is revoked, as
        /// plan §8.2's per-device capability trees require. Into the same table, taking a reference on the object.
        /// </summary>
        [KernelAllocates]
        public static Status GrantUnder(CapabilityTable table, ulong parent, KernelObject target, Rights rights, out ulong handle)
        {
            handle = 0;
            var capability = new Capability(target, rights, 0);
            var state = SpinLock.Acquire(ref s_lock);
            var status = table.Find(parent, out var above, alreadyLocked: false);
            if (status == Status.Ok)
                status = table.Insert(capability, out handle);
            if (status == Status.Ok)
            {
                target.AddReference();
                target.CapabilityAdded(rights);
                Link(above, capability);
            }

            SpinLock.Release(ref s_lock, state);
            if (status != Status.Ok)
                Kernel.Free(capability);
            return status;
        }

        /// <summary>
        /// A child of the capability <paramref name="handle"/> names in <paramref name="from"/>, which must carry
        /// <paramref name="required"/>: with its rights masked by <paramref name="rights"/> and, if it has none yet,
        /// <paramref name="badge"/>; into <paramref name="into"/>. Memory objects are move-only and are refused.
        /// </summary>
        [KernelAllocates]
        public static Status Derive(CapabilityTable from, ulong handle, Rights required, Rights rights, ulong badge, CapabilityTable into, out ulong derived)
        {
            derived = 0;
            var state = SpinLock.Acquire(ref s_lock);
            var status = from.Find(handle, out var parent, alreadyLocked: false);
            if (status == Status.Ok && (parent.Rights & required) != required)
                status = Status.MissingRights;
            if (status == Status.Ok && parent.Object.Type == ObjectType.MemoryObject)
                status = Status.WrongType;
            if (status == Status.Ok && badge != 0 && parent.Badge != 0)
                status = Status.InvalidArgument;
            if (status == Status.Ok)
            {
                var child = new Capability(parent.Object, parent.Rights & rights, badge != 0 ? badge : parent.Badge);
                status = into.Insert(child, out derived);
                if (status == Status.Ok)
                {
                    parent.Object.AddReference();
                    parent.Object.CapabilityAdded(child.Rights);
                    Link(parent, child);
                }
                else
                {
                    Kernel.Free(child);
                }
            }

            SpinLock.Release(ref s_lock, state);
            return status;
        }

        /// <summary>
        /// Moves the capability out of <paramref name="from"/> into <paramref name="into"/>, keeping its place in the tree (#37). When there is
        /// no room, it stays as it was, under the same handle (#254).
        /// </summary>
        public static Status Move(CapabilityTable from, ulong handle, Rights required, CapabilityTable into, out ulong moved)
        {
            moved = 0;
            KernelObject target = null;
            var state = SpinLock.Acquire(ref s_lock);
            var status = from.Find(handle, out var capability, alreadyLocked: false);
            if (status == Status.Ok && (capability.Rights & required) != required)
                status = Status.MissingRights;
            if (status == Status.Ok && !into.TryReserve(isWithin: from == into))
                status = Status.QuotaExceeded;
            if (status == Status.Ok)
            {
                from.Remove(capability);
                moved = into.InsertReserved(capability);
                target = capability.Object;
                target.AddReference();                  // the record may be closed in `into` as soon as the lock goes
            }

            SpinLock.Release(ref s_lock, state);
            if (target != null)
            {
                target.CapabilityMoved(capability);
                target.Release();
            }

            return status;
        }

        /// <summary>
        /// The record behind <paramref name="handle"/> in <paramref name="table"/>, as an identity (#54): it may be removed,
        /// or moved, and freed as soon as this returns, so compare it, never read it.
        /// </summary>
        public static Status Locate(CapabilityTable table, ulong handle, out Capability capability)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var status = table.Find(handle, out capability, alreadyLocked: false);
            SpinLock.Release(ref s_lock, state);
            return status;
        }

        /// <summary>Removes one capability; its children move up to its parent.</summary>
        public static Status Close(CapabilityTable table, ulong handle)
        {
            Capability removed = null;
            var state = SpinLock.Acquire(ref s_lock);
            var status = table.Find(handle, out var capability, alreadyLocked: false);
            if (status == Status.Ok)
                CloseLocked(capability, ref removed);
            SpinLock.Release(ref s_lock, state);
            ReleaseRemoved(removed);
            table.FreeOutgrown();
            return status;
        }

        /// <summary>Removes every capability derived from the one <paramref name="handle"/> names, in every table; it stays.</summary>
        public static Status Revoke(CapabilityTable table, ulong handle)
        {
            Capability removed = null;
            var state = SpinLock.Acquire(ref s_lock);
            var status = table.Find(handle, out var root, alreadyLocked: false);
            if (status == Status.Ok && (root.Rights & Rights.Revoke) == 0)
                status = Status.MissingRights;
            if (status == Status.Ok)
            {
                // Post-order: descend to a leaf, remove it, carry on from its parent. Each capability is visited a bounded
                // number of times, so the walk is linear in the subtree.
                var node = root.FirstChild;
                while (node != null)
                {
                    if (node.FirstChild != null)
                    {
                        node = node.FirstChild;
                        continue;
                    }

                    var parent = node.Parent;
                    Unlink(node);
                    Destroy(node, ref removed);
                    node = parent == root ? root.FirstChild : parent;
                }
            }

            SpinLock.Release(ref s_lock, state);
            ReleaseRemoved(removed);
            return status;
        }

        /// <summary>Closes every capability in <paramref name="table"/> (its process is gone, #40).</summary>
        public static void CloseAll(CapabilityTable table)
        {
            Capability removed = null;
            var state = SpinLock.Acquire(ref s_lock);
            for (uint i = 1; i < table.Capacity; i++)
            {
                var capability = table.At(i);
                if (capability != null)
                    CloseLocked(capability, ref removed);
            }

            // Sealed (#115): a process's table is closed once it has ended, and nothing may arrive in it afterwards.
            table.TrySetLimit(0);
            SpinLock.Release(ref s_lock, state);
            ReleaseRemoved(removed);
        }

        private static void CloseLocked(Capability capability, ref Capability removed)
        {
            // The children move up to its parent (or become roots), in order.
            var parent = capability.Parent;
            var child = capability.FirstChild;
            while (child != null)
            {
                var next = child.NextSibling;
                Unlink(child);
                if (parent != null)
                    Link(parent, child);
                child = next;
            }

            Unlink(capability);
            Destroy(capability, ref removed);
        }

        // Out of the tree already: out of its table now, and onto the caller's list, chained through NextSibling, which it releases once the
        // lock is dropped.
        private static void Destroy(Capability capability, ref Capability removed)
        {
            capability.Table?.Remove(capability);
            capability.NextSibling = removed;
            removed = capability;
        }

        /// <summary>
        /// Tells each object that a capability to it is gone, gives back the references and frees the nodes of what the caller removed. The
        /// list is the caller's own, so that all of it is done when the call returns and none of it is left to another CPU (#176): registers
        /// are unmapped, and what was carved is free again. No lock held: an endpoint that loses its last Receive capability wakes the threads
        /// queued on it (#40).
        /// </summary>
        private static void ReleaseRemoved(Capability removed)
        {
            while (removed != null)
            {
                var capability = removed;
                removed = capability.NextSibling;
                capability.NextSibling = null;
                capability.Object.CapabilityRemoved(capability);
                capability.Object.Release();
                Kernel.Free(capability);
            }
        }

        private static void Link(Capability parent, Capability child)
        {
            child.Parent = parent;
            child.PreviousSibling = null;
            child.NextSibling = parent.FirstChild;
            if (parent.FirstChild != null)
                parent.FirstChild.PreviousSibling = child;
            parent.FirstChild = child;
        }

        private static void Unlink(Capability capability)
        {
            var parent = capability.Parent;
            if (capability.PreviousSibling != null)
                capability.PreviousSibling.NextSibling = capability.NextSibling;
            else if (parent != null)
                parent.FirstChild = capability.NextSibling;
            if (capability.NextSibling != null)
                capability.NextSibling.PreviousSibling = capability.PreviousSibling;
            capability.Parent = null;
            capability.NextSibling = null;
            capability.PreviousSibling = null;
        }
    }
}
