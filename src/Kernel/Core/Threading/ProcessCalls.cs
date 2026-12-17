using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Ipc;
using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// ProcessCreate, ThreadCreate, ThreadStart, CapGrant and ProcessExitStatus (#115): how user code makes processes and
    /// threads. A new process has an empty address space and only the capabilities its creator grants it; a thread is
    /// created stopped.
    /// </summary>
    internal static unsafe class ProcessCalls
    {
        private const Rights ProcessRights = Rights.Manage | Rights.Duplicate | Rights.Transfer | Rights.Revoke;
        private const Rights SpaceRights = Rights.Manage;
        private const Rights ThreadRights = Rights.Manage | Rights.Duplicate | Rights.Transfer | Rights.Revoke;
        private const string ProcessName = "process";

        /// <summary>
        /// ProcessCreate(handles, notification, bits): writes the process's and its address space's handles to
        /// <paramref name="handles"/>; signals <paramref name="bits"/> on <paramref name="notification"/> (0 for none) when it ends.
        /// </summary>
        [KernelAllocates]
        public static Status CreateProcess(KernelThread self, ulong handles, ulong notification, ulong bits)
        {
            // The destination first: nothing is created for a call that cannot return what it made.
            var created = stackalloc ulong[2];
            created[0] = 0;
            created[1] = 0;
            var status = self.Space.CopyOut((byte*)created, handles, 2 * sizeof(ulong));
            if (status != Status.Ok)
                return status;

            Notification supervisor = null;
            if (notification != 0)
            {
                if (bits == 0)
                    return Status.InvalidArgument;
                status = self.Process.Capabilities.Lookup(notification, ObjectType.Notification, Rights.Signal, out var target, out _, out _);
                if (status != Status.Ok)
                    return status;
                supervisor = (Notification)target;
            }

            var process = Process.TryCreate(ProcessName);
            if (process == null)
            {
                supervisor?.Release();
                return Status.QuotaExceeded;
            }

            if (supervisor != null)
            {
                process.Supervise(supervisor, bits);
                supervisor.Release();
            }

            var table = self.Process.Capabilities;
            status = CapabilityTree.Grant(table, process, ProcessRights, 0, out created[0]);
            if (status == Status.Ok)
                status = CapabilityTree.Grant(table, process.Space, SpaceRights, 0, out created[1]);
            if (status == Status.Ok)
                status = self.Space.CopyOut((byte*)created, handles, 2 * sizeof(ulong));
            if (status != Status.Ok)
            {
                // Unmapped by another thread meanwhile, or the table full: give back what was made.
                if (created[0] != 0)
                    CapabilityTree.Close(table, created[0]);
                if (created[1] != 0)
                    CapabilityTree.Close(table, created[1]);
            }

            process.Release();      // the capability holds it now, or it is gone
            return status;
        }

        /// <summary>
        /// ThreadCreate(process, entry, stack, argument, threadPointer): a stopped user thread in that process (0: the
        /// caller's own). Every address must be a user one: the CPU would fault in the kernel entering user mode otherwise.
        /// </summary>
        [KernelAllocates]
        public static Status CreateThread(KernelThread self, ulong processHandle, ulong entry, ulong stack, ulong argument, ulong threadPointer, out ulong handle)
        {
            handle = 0;
            var limit = HalMmu.UserLimit;
            if (entry >= limit || stack > limit || threadPointer >= limit)
                return Status.InvalidAddress;

            Process process;
            if (processHandle == 0)
            {
                process = self.Process;
                process.AddReference();
            }
            else
            {
                var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
                if (status != Status.Ok)
                    return status;
                process = (Process)target;
            }

            var result = Status.PeerDied;
            if (!process.HasEnded && !process.Space.IsDestroyed)
            {
                var thread = Scheduler.CreateUser(process.Name, process.Space, entry, stack, argument, threadPointer);
                process.Adopt(thread);
                result = CapabilityTree.Grant(self.Process.Capabilities, thread, ThreadRights, 0, out handle);
                thread.Release();       // the capability holds it now, or it is freed
            }

            process.Release();
            return result;
        }

        /// <summary>ThreadStart(thread): once only, and only while its process lives.</summary>
        public static Status StartThread(KernelThread self, ulong handle)
        {
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Thread, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var thread = (KernelThread)target;
            status = thread.Process == null || thread.Space == null ? Status.WrongType
                : Scheduler.TryStart(thread) ? Status.Ok
                : Status.InvalidArgument;
            target.Release();
            return status;
        }

        /// <summary>CapGrant(process, handle, rights): derives the caller's capability into the process's table, with at most <paramref name="rights"/>.</summary>
        [KernelAllocates]
        public static Status Grant(KernelThread self, ulong processHandle, ulong handle, ulong rights, out ulong granted)
        {
            granted = 0;
            if ((rights & ~(ulong)Rights.All) != 0)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var process = (Process)target;
            status = CapabilityTree.Derive(self.Process.Capabilities, handle, Rights.Transfer, (Rights)rights, 0, process.Capabilities, out granted);
            target.Release();
            return status;
        }

        /// <summary>ProcessExitStatus(process): its main (first) thread's exit code once it has ended, <see cref="Status.WouldBlock"/> until then.</summary>
        public static Status ExitStatus(KernelThread self, ulong processHandle, out ulong code)
        {
            code = 0;
            var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var process = (Process)target;
            if (process.HasEnded)
                code = process.Exit.Code;
            else
                status = Status.WouldBlock;
            target.Release();
            return status;
        }
    }
}
