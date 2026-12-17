using DotKernel.Abi;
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

        [KernelAllocates]
        public static Status Create(KernelThread self, ulong pages, out ulong handle)
        {
            handle = 0;
            if (pages == 0 || pages > MemoryObject.MaxPages)
                return Status.InvalidArgument;
            var created = MemoryObject.TryCreate(self.Process.Id, pages);
            if (created == null)
                return Status.QuotaExceeded;
            var status = CapabilityTree.Grant(self.Process.Capabilities, created, MemoryRights, 0, out handle);
            created.Release();
            return status;
        }

        /// <summary>MemMap(handle, address, protection): protection is Rights bits Read, Write, Execute, within the capability's.</summary>
        public static Status Map(KernelThread self, ulong handle, ulong address, ulong protection)
        {
            if (!TryFlags(protection, out var flags))
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.MemoryObject, (Rights)protection, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            status = ((MemoryObject)target).Map(self.Space, address, flags);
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
