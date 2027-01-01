using DotOS.Abi;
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
        private const ulong MaxWeight = 0xFFFF_FFFF;

        /// <summary>
        /// ProcessCreate(handles, notification, bits, quota): writes the process's and its address space's handles to
        /// <paramref name="handles"/>; signals <paramref name="bits"/> on <paramref name="notification"/> (0 for none) when it
        /// ends. Its quota (#38) is the <see cref="ProcessQuota"/> at <paramref name="quotaAddress"/>, carved from the caller's,
        /// which also pays for the process itself.
        /// </summary>
        [KernelAllocates]
        public static Status CreateProcess(KernelThread self, ulong handles, ulong notification, ulong bits, ulong quotaAddress)
        {
            // The destination first: nothing is created for a call that cannot return what it made.
            var created = stackalloc ulong[2];
            created[0] = 0;
            created[1] = 0;
            var status = self.Space.CopyOut((byte*)created, handles, 2 * sizeof(ulong));
            if (status != Status.Ok)
                return status;

            var request = default(ProcessQuota);
            status = quotaAddress == 0 ? Status.InvalidArgument : self.Space.CopyIn(quotaAddress, (byte*)&request, ProcessQuota.Size);
            if (status != Status.Ok)
                return status;
            if (request.MemoryBytes == 0 || request.Threads == 0 || request.Capabilities == 0 || request.CpuWeight == 0
                || request.Capabilities > CapabilityTable.MaxSlots || request.CpuWeight > MaxWeight
                || request.MemoryGuaranteed > request.MemoryBytes)
                return Status.InvalidArgument;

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

            var payer = self.Process.Quota;
            if (payer == null || !payer.TryCharge(Charges.Process, 0))
            {
                supervisor?.Release();
                return Status.QuotaExceeded;
            }

            var process = Process.TryCreate(ProcessName);
            if (process == null)
            {
                payer.Refund(Charges.Process, 0);
                supervisor?.Release();
                return Status.QuotaExceeded;
            }

            process.AttachCharge(payer, Charges.Process, 0);
            var group = Scheduler.CreateGroup(ProcessName, (uint)request.CpuWeight);
            status = payer.TryCarve(new MemoryTerms(request.MemoryBytes, request.MemoryGuaranteed, request.MemoryHeadroom), request.Threads, (uint)request.Capabilities, (uint)request.CpuWeight, process.Capabilities, group, out var quota);
            if (status != Status.Ok)
            {
                Kernel.Free(group);
                supervisor?.Release();
                process.Release();          // never started: torn down, and the caller refunded
                return status;
            }

            process.AttachQuota(quota);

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
            var quota = process.Quota;
            if (process.HasEnded || process.Space.IsDestroyed)
            {
            }
            else if (quota != null && !quota.TryCharge(Charges.Thread, 1))
            {
                result = Status.QuotaExceeded;      // the thread's own process pays (#38)
            }
            else
            {
                var thread = Scheduler.CreateUser(process.Name, process.Space, entry, stack, argument, threadPointer, process.Group);
                if (quota != null)
                    thread.AttachCharge(quota, Charges.Thread, 1);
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

        /// <summary>QuotaGet(process, info): the process's <see cref="QuotaInfo"/> (0: the caller's own; another needs Manage).</summary>
        public static Status GetQuota(KernelThread self, ulong processHandle, ulong info)
        {
            Process process;
            KernelObject named = null;
            if (processHandle == 0)
            {
                process = self.Process;
            }
            else
            {
                var found = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out named, out _, out _);
                if (found != Status.Ok)
                    return found;
                process = (Process)named;
            }

            var quota = process.Quota;
            var described = quota == null ? default : quota.Describe();
            named?.Release();
            return self.Space.CopyOut((byte*)&described, info, QuotaInfo.Size);
        }

        /// <summary>
        /// ProcessExit(code) (#44): ends the caller's whole process. Its exit record becomes <see cref="ProcessEnd.Exited"/> with
        /// <paramref name="code"/> (unless the process was already being killed), every other thread is asked to exit as a
        /// kill would (#40), and the calling thread exits. A thread without a process just exits.
        /// </summary>
        public static void ExitProcess(KernelThread self, ulong code)
        {
            self.Process?.Kill(new ProcessExit(ProcessEnd.Exited, code, default));
            Scheduler.ExitCurrent(code);
        }

        /// <summary>
        /// ProcessKill(process) (#56, needs <see cref="Rights.Manage"/>): ends another process as a fault would, its exit
        /// record <see cref="ProcessEnd.Killed"/> with <see cref="ProcessFaults.KilledExitCode"/>, unless it has ended already.
        /// Its threads leave as from any kill (#40). The caller's own process is refused: that is ProcessExit.
        /// </summary>
        public static Status Kill(KernelThread self, ulong processHandle)
        {
            var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var process = (Process)target;
            if (process == self.Process)
                status = Status.InvalidArgument;
            else
                process.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
            target.Release();
            return status;
        }

        /// <summary>
        /// ProcessSetName(process, name, length) (#125, needs <see cref="Rights.Manage"/>): 1 to <see cref="MaxNameLength"/>
        /// printable ASCII characters, which the logs and fault reports then call the process and every thread made in it
        /// afterwards. Only before its first thread exists (<see cref="Status.InvalidArgument"/> after), so a name never
        /// changes under a running program.
        /// </summary>
        [KernelAllocates]
        public static Status SetName(KernelThread self, ulong processHandle, ulong nameAddress, ulong length)
        {
            if (length == 0 || length > MaxNameLength)
                return Status.InvalidArgument;
            var bytes = stackalloc byte[MaxNameLength];
            var status = self.Space.CopyIn(nameAddress, bytes, length);
            if (status != Status.Ok)
                return status;
            var chars = new char[(int)length];
            for (var i = 0; i < (int)length; i++)
            {
                if (bytes[i] < 0x21 || bytes[i] > 0x7E)
                    return Status.InvalidArgument;
                chars[i] = (char)bytes[i];
            }

            status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var renamed = ((Process)target).TryRename(new string(chars));
            target.Release();
            return renamed ? Status.Ok : Status.InvalidArgument;
        }

        public const int MaxNameLength = 31;

        /// <summary>
        /// ProcessExitRecord(process, info) (#60, needs <see cref="Rights.Manage"/>): how it ended, for its supervisor's crash
        /// report. A running process gives <see cref="Status.WouldBlock"/>.
        /// </summary>
        public static Status ExitRecord(KernelThread self, ulong processHandle, ulong infoAddress)
        {
            var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var process = (Process)target;
            var info = default(ExitRecordInfo);
            if (!process.HasEnded)
            {
                status = Status.WouldBlock;
            }
            else
            {
                var exit = process.Exit;
                info.End = exit.End == ProcessEnd.Exited ? 1UL : exit.End == ProcessEnd.Faulted ? 2UL : 3UL;
                info.Code = exit.Code;
                if (exit.End == ProcessEnd.Faulted)
                {
                    info.ProgramCounter = exit.Trap.ProgramCounter;
                    info.HasAddress = exit.Trap.HasAddress ? 1UL : 0;
                    info.Address = exit.Trap.Address;
                    var name = exit.Trap.Name;
                    for (var i = 0; name != null && i < name.Length && i < ExitRecordInfo.NameBytes - 1; i++)
                        info.Name[i] = name[i] < 0x80 ? (byte)name[i] : (byte)'?';
                }
            }

            target.Release();
            return status == Status.Ok ? self.Space.CopyOut((byte*)&info, infoAddress, ExitRecordInfo.Size) : status;
        }

        /// <summary>ProcessExitStatus(process): its exit code once it has ended (its main thread's, or ProcessExit's), <see cref="Status.WouldBlock"/> until then.</summary>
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
