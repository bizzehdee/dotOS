using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>MemCreate, MemMap, MemUnmap and MemProtect (#37) on move-only memory objects.</summary>
    internal static class MemoryCalls
    {
        // Move-only: no Duplicate.
        private const Rights MemoryRights = Rights.Read | Rights.Write | Rights.Execute | Rights.Transfer | Rights.Revoke;

        /// <summary>
        /// MemCreate(pages, space): the caller's memory object, whose frames come from its own NUMA node, or from that of the
        /// address space that <paramref name="spaceHandle"/> names, with Manage, when it is made for that one (#103).
        /// </summary>
        [KernelAllocates]
        public static Status Create(KernelThread self, ulong pages, ulong spaceHandle, out ulong handle)
        {
            handle = 0;
            if (pages == 0 || pages > MemoryObject.MaxPages)
                return Status.InvalidArgument;
            var node = self.Space.HomeNode;
            if (spaceHandle != 0)
            {
                var found = self.Process.Capabilities.Lookup(spaceHandle, ObjectType.AddressSpace, Rights.Manage, out var named, out _, out _);
                if (found != Status.Ok)
                    return found;
                node = ((AddressSpace)named).HomeNode;
                named.Release();
            }

            // Charged before anything is allocated (#38).
            var quota = self.Process.Quota;
            var charge = Charges.MemoryObject(pages);
            if (quota != null && !quota.TryCharge(charge, 0))
                return Status.QuotaExceeded;
            var created = MemoryObject.TryCreate(self.Process.Id, node, pages);
            if (created == null)
            {
                quota?.Refund(charge, 0);
                return Status.QuotaExceeded;
            }

            if (quota != null)
                created.AttachCharge(quota, charge, 0);
            var status = CapabilityTree.Grant(self.Process.Capabilities, created, MemoryRights, 0, out handle);
            created.Release();
            return status;
        }

        /// <summary>
        /// MemMap(handle, address, protection, space): protection is Rights bits Read, Write, Execute, within the capability's;
        /// space is an address space capability with Manage (#115), or 0 for the caller's own.
        /// </summary>
        public static Status Map(KernelThread self, ulong handle, ulong address, ulong protection, ulong spaceHandle)
        {
            if (!TryFlags(protection, out var flags))
                return Status.InvalidArgument;
            var table = self.Process.Capabilities;
            var status = table.Lookup(handle, ObjectType.MemoryObject, (Rights)protection, out var target, out _, out _);
            if (status != Status.Ok)
                return status;

            var space = self.Space;
            KernelObject named = null;
            if (spaceHandle != 0)
            {
                status = table.Lookup(spaceHandle, ObjectType.AddressSpace, Rights.Manage, out named, out _, out _);
                space = (AddressSpace)named;
            }

            if (status == Status.Ok)
                status = ((MemoryObject)target).Map(space, address, flags);
            named?.Release();
            target.Release();
            return status;
        }

        public static Status Unmap(KernelThread self, ulong handle)
        {
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.MemoryObject, Rights.None, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            ((MemoryObject)target).Unmap();
            target.Release();
            return Status.Ok;
        }

        public static Status Protect(KernelThread self, ulong handle, ulong protection)
        {
            if (!TryFlags(protection, out var flags))
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.MemoryObject, (Rights)protection, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            status = ((MemoryObject)target).Protect(flags);
            target.Release();
            return status;
        }

        // Read, Write, Execute only, at least Read, never Write and Execute together.
        private static bool TryFlags(ulong protection, out PageFlags flags)
        {
            var rights = (Rights)protection;
            flags = PageFlags.None;
            if ((rights & ~(Rights.Read | Rights.Write | Rights.Execute)) != 0 || (rights & Rights.Read) == 0
                || (rights & (Rights.Write | Rights.Execute)) == (Rights.Write | Rights.Execute))
                return false;
            flags = PageFlags.Read | ((rights & Rights.Write) != 0 ? PageFlags.Write : 0) | ((rights & Rights.Execute) != 0 ? PageFlags.Execute : 0);
            return true;
        }
    }
}
