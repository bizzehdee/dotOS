using System.Runtime;
using System.Runtime.CompilerServices;
using DotOS.Abi;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// The kernel's calls (plan §7, wiki page System-calls), one typed wrapper for each the kernel implements (#42),
    /// all through the architecture's one stub (Runtime/&lt;Arch&gt;/Start.S). A value comes back through an <c>out</c>
    /// parameter; the status is the result.
    /// </summary>
    internal static unsafe class Syscalls
    {
        // registers[0] the number, [1..6] the six arguments; the status comes back as the result and result registers
        // 1-6 (the value, or a received message's badge, info and words, #35) in registers[1..6].
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_syscall6")]
        private static extern Status Call6(ulong* registers);

        /// <summary>Any number with any six arguments, for test programs (#32); the value comes back in <paramref name="registers"/>[1].</summary>
        public static Status Raw(ulong* registers) => Call6(registers);

        private static Status Call(SyscallNumber number, out ulong value, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0)
        {
            var registers = stackalloc ulong[7];
            registers[0] = (ulong)number;
            registers[1] = a0;
            registers[2] = a1;
            registers[3] = a2;
            registers[4] = a3;
            registers[5] = a4;
            registers[6] = 0;
            var status = Call6(registers);
            value = registers[1];
            return status;
        }

        private static Status Call(SyscallNumber number, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0) =>
            Call(number, out _, a0, a1, a2, a3);

        // Debug and threads (M6).
        public static Status DebugPrint(byte* text, ulong length) => Call(SyscallNumber.DebugPrint, (ulong)text, length);

        public static Status Yield() => Call(SyscallNumber.Yield);

        public static void ThreadExit(ulong code)
        {
            Call(SyscallNumber.ThreadExit, code);
            while (true)
            {
            }
        }

        /// <summary>Ends this whole process with <paramref name="code"/> as its exit status (#44): every thread stops.</summary>
        public static void ProcessExit(ulong code)
        {
            Call(SyscallNumber.ProcessExit, code);
            while (true)
            {
            }
        }

        // Capabilities (#33, #34).
        public static Status CapDuplicate(ulong handle, Rights rights, ulong badge, out ulong duplicate) =>
            Call(SyscallNumber.CapDuplicate, out duplicate, handle, (ulong)rights, badge);

        public static Status CapClose(ulong handle) => Call(SyscallNumber.CapClose, handle);

        public static Status CapRevoke(ulong handle) => Call(SyscallNumber.CapRevoke, handle);

        /// <summary>The object's type in bits 0-7 and the capability's rights from bit 8.</summary>
        public static Status CapInfo(ulong handle, out ulong info) => Call(SyscallNumber.CapInfo, out info, handle);

        public static Status CapGrant(ulong process, ulong handle, Rights rights, out ulong granted) =>
            Call(SyscallNumber.CapGrant, out granted, process, handle, (ulong)rights);

        // IPC (#35, #36).
        public static Status EndpointCreate(out ulong endpoint) => Call(SyscallNumber.EndpointCreate, out endpoint);

        public static Status IpcBufferSet(ulong address) => Call(SyscallNumber.IpcBufferSet, address);

        /// <summary>
        /// Send, Call, Recv, Reply or ReplyRecv on <paramref name="handle"/> with <paramref name="message"/>'s info and
        /// words; a call that receives leaves what arrived in <paramref name="message"/>.
        /// </summary>
        public static Status Ipc(SyscallNumber operation, ulong handle, ref IpcRegisters message)
        {
            var registers = stackalloc ulong[7];
            registers[0] = (ulong)operation;
            registers[1] = handle;
            registers[2] = message.Info;
            registers[3] = message.Word0;
            registers[4] = message.Word1;
            registers[5] = message.Word2;
            registers[6] = message.Word3;
            var status = Call6(registers);
            if (operation != SyscallNumber.Send && operation != SyscallNumber.Reply)
            {
                message.Badge = registers[1];
                message.Info = registers[2];
                message.Word0 = registers[3];
                message.Word1 = registers[4];
                message.Word2 = registers[5];
                message.Word3 = registers[6];
            }

            return status;
        }

        public static Status NotificationCreate(out ulong notification) => Call(SyscallNumber.NotificationCreate, out notification);

        public static Status NotifySignal(ulong notification, ulong bits) => Call(SyscallNumber.NotifySignal, notification, bits);

        /// <summary>Waits for any bit; <paramref name="bits"/> are the ones that were set. <paramref name="flags"/> as the kernel defines them.</summary>
        public static Status NotifyWait(ulong notification, ulong flags, out ulong bits) =>
            Call(SyscallNumber.NotifyWait, out bits, notification, flags);

        /// <summary>As the other overload, waiting at most <paramref name="timeoutNanoseconds"/> (0: for ever, #53).</summary>
        public static Status NotifyWait(ulong notification, ulong flags, ulong timeoutNanoseconds, out ulong bits) =>
            Call(SyscallNumber.NotifyWait, out bits, notification, flags, timeoutNanoseconds);

        // Memory objects (#37, #115).
        public static Status MemCreate(ulong pages, out ulong memory) => Call(SyscallNumber.MemCreate, out memory, pages);

        /// <summary>As the other overload, but near the process whose address space <paramref name="space"/> is (Manage), for which it is meant (#103).</summary>
        public static Status MemCreateFor(ulong space, ulong pages, out ulong memory) => Call(SyscallNumber.MemCreate, out memory, pages, space);

        /// <summary>Maps <paramref name="memory"/> at <paramref name="address"/> in <paramref name="space"/>, 0 for this process's own.</summary>
        public static Status MemMap(ulong memory, ulong address, Rights protection, ulong space = 0) =>
            Call(SyscallNumber.MemMap, memory, address, (ulong)protection, space);

        public static Status MemUnmap(ulong memory) => Call(SyscallNumber.MemUnmap, memory);

        public static Status MemProtect(ulong memory, Rights protection) => Call(SyscallNumber.MemProtect, memory, (ulong)protection);

        // Processes and threads (#115, #38).
        /// <summary>Writes the process and address-space handles to <paramref name="handles"/>[0..1].</summary>
        public static Status ProcessCreate(ulong* handles, ulong notification, ulong bits, ProcessQuota* quota) =>
            Call(SyscallNumber.ProcessCreate, (ulong)handles, notification, bits, (ulong)quota);

        /// <summary>A stopped thread in <paramref name="process"/> (0: this one).</summary>
        public static Status ThreadCreate(ulong process, ulong entry, ulong stack, ulong argument, ulong threadPointer, out ulong thread) =>
            Call(SyscallNumber.ThreadCreate, out thread, process, entry, stack, argument, threadPointer);

        public static Status ThreadStart(ulong thread) => Call(SyscallNumber.ThreadStart, thread);

        public static Status ProcessExitStatus(ulong process, out ulong code) => Call(SyscallNumber.ProcessExitStatus, out code, process);

        public static Status QuotaGet(ulong process, QuotaInfo* info) => Call(SyscallNumber.QuotaGet, process, (ulong)info);

        // Suspension and state (#41).
        public static Status ThreadSuspend(ulong thread) => Call(SyscallNumber.ThreadSuspend, thread);

        public static Status ThreadResume(ulong thread) => Call(SyscallNumber.ThreadResume, thread);

        public static Status ThreadGetState(ulong thread, ThreadRegisters* state) => Call(SyscallNumber.ThreadGetState, thread, (ulong)state);

        /// <summary>Runs a stopped thread of another process for one instruction once it goes on (#194).</summary>
        public static Status ThreadStep(ulong thread) => Call(SyscallNumber.ThreadStep, thread);

        public static Status ThreadSetState(ulong thread, ThreadRegisters* state) => Call(SyscallNumber.ThreadSetState, thread, (ulong)state);

        // Futexes (#41).
        /// <summary>Waits while the 32-bit word at <paramref name="address"/> is <paramref name="expected"/>, for at most <paramref name="timeoutNanoseconds"/> (0: for ever).</summary>
        public static Status FutexWait(uint* address, uint expected, ulong timeoutNanoseconds) =>
            Call(SyscallNumber.FutexWait, (ulong)address, expected, timeoutNanoseconds);

        public static Status FutexWake(uint* address, ulong count, out ulong woken) => Call(SyscallNumber.FutexWake, out woken, (ulong)address, count);

        // Hardware (#54).
        public static Status HardwareCreate(ulong root, HardwareKind kind, ulong a, ulong b, ulong c, out ulong handle) =>
            Call(SyscallNumber.HardwareCreate, out handle, root, (ulong)kind, a, b, c);

        public static Status MmioMap(ulong region, ulong address, ulong flags) => Call(SyscallNumber.MmioMap, region, address, flags);

        public static Status DmaAlloc(ulong root, ulong pages, ulong flags, DmaInfo* info) => Call(SyscallNumber.DmaAlloc, root, pages, flags, (ulong)info);

        public static Status DmaSync(ulong memory, ulong offset, ulong length, ulong direction) => Call(SyscallNumber.DmaSync, memory, offset, length, direction);

        public static Status IoPortGrant(ulong range) => Call(SyscallNumber.IoPortGrant, range);

        public static Status MsiConfigure(ulong root, ulong deviceId, MsiInfo* info) => Call(SyscallNumber.MsiConfigure, root, deviceId, (ulong)info);

        public static Status IrqBind(ulong irq, ulong notification, ulong bits) => Call(SyscallNumber.IrqBind, irq, notification, bits);

        public static Status IrqAck(ulong irq) => Call(SyscallNumber.IrqAck, irq);

        /// <summary>64 bits of the kernel's random numbers (#48).</summary>
        public static Status RandomGet(out ulong value) => Call(SyscallNumber.RandomGet, out value);

        /// <summary>How many CPUs are on (#229).</summary>
        public static Status CpuCount(out ulong online) => Call(SyscallNumber.CpuCount, out online);

        /// <summary>The kernel clock's monotonic nanoseconds since boot (#56).</summary>
        public static Status ClockGet(out ulong nanoseconds) => Call(SyscallNumber.ClockGet, out nanoseconds);

        /// <summary>Ends another process (#56); needs Manage on it.</summary>
        public static Status ProcessKill(ulong process) => Call(SyscallNumber.ProcessKill, process);

        public static Status EndpointShut(ulong endpoint, ulong reason) => Call(SyscallNumber.EndpointShut, endpoint, reason);

        public static Status SerialRead(ulong console, byte* buffer, ulong length, ulong timeout, out ulong count) =>
            Call(SyscallNumber.SerialRead, out count, console, (ulong)buffer, length, timeout);

        public static Status SerialWrite(ulong console, byte* buffer, ulong length) => Call(SyscallNumber.SerialWrite, console, (ulong)buffer, length);

        public static Status FirmwareRegionAccess(ulong regions, ulong what, ulong address, ulong value, out ulong result) =>
            Call(SyscallNumber.FirmwareRegionAccess, out result, regions, what, address, value);

        public static Status FirmwareEvent(ulong regions, ulong operation, out ulong result) =>
            Call(SyscallNumber.FirmwareEvent, out result, regions, operation);

        /// <summary>Turns the machine off or restarts it (#79); returns only when it is refused.</summary>
        public static Status MachineStop(ulong root, ulong action, ulong sleepType) => Call(SyscallNumber.MachineStop, root, action, sleepType);

        /// <summary>Looks at a CPU, stops it or starts it again (#101).</summary>
        public static Status MachinePower(ulong root, ulong profile) => Call(SyscallNumber.MachinePower, out _, root, profile);

        public static Status MachineCpu(ulong root, ulong cpu, ulong action, out ulong isOnline) => Call(SyscallNumber.MachineCpu, out isOnline, root, cpu, action);

        public static Status KernelLogRead(ulong root, KernelLogInfo* info) => Call(SyscallNumber.KernelLogRead, root, (ulong)info);

        public static Status ProcessExitRecord(ulong process, ExitRecordInfo* info) => Call(SyscallNumber.ProcessExitRecord, process, (ulong)info);

        public static Status ProcessSetName(ulong process, byte* name, ulong length) => Call(SyscallNumber.ProcessSetName, process, (ulong)name, length);

        // Debugging (#61).
        /// <summary>The process's thread with the lowest number above <paramref name="after"/> (#61).</summary>
        public static Status ProcessThread(ulong process, ulong after, ProcessThreadInfo* info) => Call(SyscallNumber.ProcessThread, process, after, (ulong)info);

        /// <summary>Copies from another process's memory (#61), at most <see cref="DebugLimits.MaxReadBytes"/>.</summary>
        public static Status ProcessRead(ulong process, ulong address, byte* buffer, ulong length) =>
            Call(SyscallNumber.ProcessRead, process, address, (ulong)buffer, length);

        /// <summary>Copies to another process's memory (#193), at most <see cref="DebugLimits.MaxWriteBytes"/>.</summary>
        public static Status ProcessWrite(ulong process, ulong address, byte* buffer, ulong length) =>
            Call(SyscallNumber.ProcessWrite, process, address, (ulong)buffer, length);

        // Exception ports (#41).
        public static Status ExceptionPortBind(ulong target, ulong endpoint) => Call(SyscallNumber.ExceptionPortBind, target, endpoint);

        public static Status ExceptionReply(ulong action, ThreadRegisters* state) => Call(SyscallNumber.ExceptionReply, action, (ulong)state);
    }

    /// <summary>An IPC call's registers (#35): what goes in and what a receiving call brings back.</summary>
    internal struct IpcRegisters
    {
        public ulong Badge;
        public ulong Info;
        public ulong Word0;
        public ulong Word1;
        public ulong Word2;
        public ulong Word3;
    }
}
