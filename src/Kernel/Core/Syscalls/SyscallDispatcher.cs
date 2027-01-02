using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Ipc;
using DotKernel.Core.Mm;
using DotKernel.Core.Debug;
using DotKernel.Core.Hardware;
using DotKernel.Core.Security;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using Time = DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Syscalls
{
    /// <summary>
    /// The portable syscall dispatcher (#28, plan §7). Every architecture's syscall arrives here as a
    /// <see cref="TrapKind.Syscall"/> trap, with interrupts enabled, from a user thread. The number is clamped
    /// (<see cref="SyscallTable"/>) before it selects a handler; every argument is checked by the handler that uses it,
    /// and user memory is reached only through <c>AddressSpace.CopyIn</c> and <c>CopyOut</c>. Only the result
    /// registers change: the rest of the caller's registers come back from its trap frame as it left them.
    /// </summary>
    internal static unsafe class SyscallDispatcher
    {
        /// <summary>The longest text <see cref="SyscallNumber.DebugPrint"/> takes.</summary>
        public const ulong MaxDebugPrint = 512;

        [KernelAllocates]
        public static void Dispatch(TrapFrame* frame)
        {
            HalSyscall.ResumeAfterSyscall(frame);
            var number = (SyscallNumber)SyscallTable.Clamp(HalSyscall.Number(frame), (ulong)SyscallNumber.Count);
            ulong value = 0;
            Status status;
            switch (number)
            {
                case SyscallNumber.DebugPrint:
                    status = DebugPrint(HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1));
                    break;
                case SyscallNumber.ThreadExit:
                    Scheduler.ExitCurrent(HalSyscall.Argument(frame, 0));
                    status = Status.Ok;     // not reached
                    break;
                case SyscallNumber.ProcessExit:
                    ProcessCalls.ExitProcess(Scheduler.Current, HalSyscall.Argument(frame, 0));
                    status = Status.Ok;     // not reached
                    break;
                case SyscallNumber.CapDuplicate:
                    status = CapDuplicate(HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), out value);
                    break;
                case SyscallNumber.CapClose:
                    status = Table(out var closing) ? CapabilityTree.Close(closing, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.CapRevoke:
                    status = Table(out var revoking) ? CapabilityTree.Revoke(revoking, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.EndpointCreate:
                    status = HasProcess(out var creator) ? IpcCalls.EndpointCreate(creator, out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.IpcBufferSet:
                    status = HasProcess(out var owner) ? IpcCalls.BufferSet(owner, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.Send:
                case SyscallNumber.Call:
                case SyscallNumber.Recv:
                case SyscallNumber.Reply:
                case SyscallNumber.ReplyRecv:
                    Ipc(frame, number);
                    return;
                case SyscallNumber.NotificationCreate:
                    status = HasProcess(out var maker) ? NotificationCalls.Create(maker, out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.NotifySignal:
                    status = HasProcess(out var signaller) ? NotificationCalls.Signal(signaller, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.NotifyWait:
                    status = HasProcess(out var waiter) ? NotificationCalls.Wait(waiter, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.IrqBind:
                    status = HasProcess(out var binder) ? NotificationCalls.Bind(binder, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.IrqAck:
                    status = HasProcess(out var acker) ? NotificationCalls.Acknowledge(acker, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.HardwareCreate:
                    status = HasProcess(out var carver)
                        ? HardwareCalls.Create(carver, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3), HalSyscall.Argument(frame, 4), out value)
                        : Status.InvalidHandle;
                    break;
                case SyscallNumber.MmioMap:
                    status = HasProcess(out var mmioMapper) ? HardwareCalls.MmioMap(mmioMapper, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.DmaAlloc:
                    status = HasProcess(out var dmaAllocator) ? HardwareCalls.DmaAlloc(dmaAllocator, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.DmaSync:
                    status = HasProcess(out var dmaSyncer) ? HardwareCalls.DmaSync(dmaSyncer, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.IoPortGrant:
                    status = HasProcess(out var portUser) ? HardwareCalls.IoPortGrant(portUser, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MsiConfigure:
                    status = HasProcess(out var msiUser) ? HardwareCalls.MsiConfigure(msiUser, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessCreate:
                    status = HasProcess(out var parent) ? ProcessCalls.CreateProcess(parent, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadCreate:
                    status = HasProcess(out var spawner)
                        ? ProcessCalls.CreateThread(spawner, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3), HalSyscall.Argument(frame, 4), out value)
                        : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadStart:
                    status = HasProcess(out var starter) ? ProcessCalls.StartThread(starter, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.CapGrant:
                    status = HasProcess(out var granter) ? ProcessCalls.Grant(granter, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.QuotaGet:
                    status = HasProcess(out var accountant) ? ProcessCalls.GetQuota(accountant, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessExitStatus:
                    status = HasProcess(out var watcher) ? ProcessCalls.ExitStatus(watcher, HalSyscall.Argument(frame, 0), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MemCreate:
                    status = HasProcess(out var allocator) ? MemoryCalls.Create(allocator, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MemMap:
                    status = HasProcess(out var mapper) ? MemoryCalls.Map(mapper, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MemUnmap:
                    status = HasProcess(out var unmapper) ? MemoryCalls.Unmap(unmapper, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MemProtect:
                    status = HasProcess(out var protector) ? MemoryCalls.Protect(protector, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadSuspend:
                    status = HasProcess(out var suspender) ? ThreadControl.Suspend(suspender, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadResume:
                    status = HasProcess(out var resumer) ? ThreadControl.Resume(resumer, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadGetState:
                    status = HasProcess(out var reader) ? ThreadControl.GetState(reader, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadSetState:
                    status = HasProcess(out var writer) ? ThreadControl.SetState(writer, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ThreadStep:
                    status = HasProcess(out var stepper) ? SingleStep.Ask(stepper, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.FutexWait:
                    status = HasProcess(out var sleeper) ? Futex.Wait(sleeper, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.FutexWake:
                    status = HasProcess(out var waker) ? Futex.Wake(waker, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ExceptionPortBind:
                    status = HasProcess(out var handler) ? ExceptionPorts.Bind(handler, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ExceptionReply:
                    status = HasProcess(out var answerer) ? IpcCalls.ExceptionReply(answerer, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.CapInfo:
                    status = CapInfo(HalSyscall.Argument(frame, 0), out value);
                    break;
                case SyscallNumber.SerialRead:
                    status = HasProcess(out var typist) ? Hardware.SerialConsole.Read(typist, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.SerialWrite:
                    status = HasProcess(out var printer) ? Hardware.SerialConsole.Write(printer, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.FirmwareRegionAccess:
                    status = HasProcess(out var firmware) ? Hardware.FirmwareRegions.Access(firmware, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.FirmwareEvent:
                    status = HasProcess(out var eventOwner) ? Hardware.FirmwareRegions.Event(eventOwner, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MachineStop:
                    status = HasProcess(out var stopper) ? Hardware.HardwareCalls.StopMachine(stopper, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MachineCpu:
                    status = HasProcess(out var changer) ? Hardware.HardwareCalls.ChangeCpu(changer, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), out value) : Status.InvalidHandle;
                    break;
                case SyscallNumber.MachinePower:
                    status = HasProcess(out var chooser) ? Hardware.HardwareCalls.UsePowerProfile(chooser, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.KernelLogRead:
                    status = HasProcess(out var logReader) ? Debug.KernelLogCalls.Read(logReader, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessSetName:
                    status = HasProcess(out var namer) ? ProcessCalls.SetName(namer, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessThread:
                    status = HasProcess(out var finder) ? DebugCalls.NextThread(finder, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessRead:
                    status = HasProcess(out var inspector) ? DebugCalls.Read(inspector, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessWrite:
                    status = HasProcess(out var debugger) ? DebugCalls.Write(debugger, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), HalSyscall.Argument(frame, 3)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessExitRecord:
                    status = HasProcess(out var recordReader) ? ProcessCalls.ExitRecord(recordReader, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.EndpointShut:
                    status = HasProcess(out var shutter) ? IpcCalls.EndpointShut(shutter, HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ProcessKill:
                    status = HasProcess(out var killer) ? ProcessCalls.Kill(killer, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.ClockGet:
                    // The kernel clock's monotonic nanoseconds since boot (#56). No capability: a process can already time
                    // itself with the CPU's counter, which every architecture here leaves readable in user mode.
                    value = Time.Clock.Nanoseconds;
                    status = Status.Ok;
                    break;
                case SyscallNumber.RandomGet:
                    // 64 bits of the kernel's random numbers (#48): for a loader's ASLR and its children's start-up randomness.
                    value = KernelRandom.Next();
                    status = Status.Ok;
                    break;
                case SyscallNumber.CpuCount:
                    // How many CPUs are on (#229). No capability: a process can find out with threads and a clock.
                    value = (ulong)Cpus.OnlineCount;
                    status = Status.Ok;
                    break;
                case SyscallNumber.Yield:
                    Scheduler.Yield();
                    status = Status.Ok;
                    break;
                default:
                    status = IsDefined(number) ? Status.NotImplemented : Status.InvalidSyscall;
                    break;
            }

            HalSyscall.SetResult(frame, (ulong)status, value);
        }

        // DebugPrint(text, length): logs `user <thread>: <text>`, non-printable bytes as '?'.
        private static Status DebugPrint(ulong text, ulong length)
        {
            if (length > MaxDebugPrint)
                return Status.InvalidArgument;
            var thread = Scheduler.Current;
            var buffer = stackalloc byte[(int)MaxDebugPrint];
            var status = thread.Space.CopyIn(text, buffer, length);
            if (status != Status.Ok)
                return status;

            for (ulong i = 0; i < length; i++)
            {
                if (buffer[i] < 0x20 || buffer[i] > 0x7E)
                    buffer[i] = (byte)'?';
            }

            KernelLog.Write("user ");
            KernelLog.Write(thread.Name);
            KernelLog.Write(": ");
            KernelLog.WriteAscii(buffer, (int)length);
            KernelLog.WriteLine();
            return Status.Ok;
        }

        // CapDuplicate(handle, rights, badge): a child in the same table, with at most those rights (#34).
        [KernelAllocates]
        private static Status CapDuplicate(ulong handle, ulong rights, ulong badge, out ulong duplicate)
        {
            duplicate = 0;
            return Table(out var table)
                ? CapabilityTree.Derive(table, handle, Rights.Duplicate, (Rights)rights, badge, table, out duplicate)
                : Status.InvalidHandle;
        }

        // The IPC calls (#35): the argument registers are the endpoint handle, the info and 4 words; a call that receives
        // returns status, badge, info and 4 words in the seven result registers.
        [KernelAllocates]
        private static void Ipc(TrapFrame* frame, SyscallNumber number)
        {
            if (!HasProcess(out var self))
            {
                HalSyscall.SetResult(frame, (ulong)Status.InvalidHandle, 0);
                return;
            }

            var handle = HalSyscall.Argument(frame, 0);
            IpcMessage message = default;
            message.Info = HalSyscall.Argument(frame, 1);
            for (var i = 0; i < 4; i++)
                message.Words[i] = HalSyscall.Argument(frame, 2 + i);

            Status status;
            IpcMessage received = default;
            switch (number)
            {
                case SyscallNumber.Send:
                    status = IpcCalls.Send(self, handle, message, call: false, out _);
                    HalSyscall.SetResult(frame, (ulong)status, 0);
                    return;
                case SyscallNumber.Reply:
                    status = IpcCalls.Reply(self, message);
                    HalSyscall.SetResult(frame, (ulong)status, 0);
                    return;
                case SyscallNumber.Call:
                    status = IpcCalls.Send(self, handle, message, call: true, out received);
                    break;
                case SyscallNumber.ReplyRecv:
                    status = IpcCalls.Reply(self, message, thenReceive: true);
                    if (status == Status.Ok)
                        status = IpcCalls.Receive(self, handle, MessageInfo.IsNonBlocking(message.Info), out received);
                    break;
                default:
                    status = IpcCalls.Receive(self, handle, MessageInfo.IsNonBlocking(message.Info), out received);
                    break;
            }

            HalSyscall.SetReturn(frame, 0, (ulong)status);
            HalSyscall.SetReturn(frame, 1, received.Badge);
            HalSyscall.SetReturn(frame, 2, received.Info);
            for (var i = 0; i < 4; i++)
                HalSyscall.SetReturn(frame, 3 + i, received.Words[i]);
        }

        private static bool HasProcess(out KernelThread self)
        {
            self = Scheduler.Current;
            return self.Process != null;
        }

        // The calling process's capabilities; a thread with no process (a kernel test's) has none.
        private static bool Table(out CapabilityTable table)
        {
            table = Scheduler.Current.Process?.Capabilities;
            return table != null;
        }

        // CapInfo(handle): the object's type in bits 0-7 and the capability's rights in bits 8-31 (#33); for a memory
        // object, its size in pages in bits 32-63, so a holder can map it without guessing (#48).
        private static Status CapInfo(ulong handle, out ulong value)
        {
            value = 0;
            var process = Scheduler.Current.Process;
            if (process == null)
                return Status.InvalidHandle;
            var status = process.Capabilities.Lookup(handle, ObjectType.None, Rights.None, out var target, out var rights, out _);
            if (status != Status.Ok)
                return status;
            value = (ulong)target.Type | ((ulong)rights << 8);
            // Bits 32-63: a memory object's or MMIO region's pages; an I/O port range's first port (32-47) and count - 1 (48-63).
            if (target is MappedObject mapped)
                value |= mapped.Pages << 32;
            else if (target is Hardware.IoPortRange ports)
                value |= ((ulong)ports.First << 32) | ((ulong)(ports.Count - 1) << 48);
            target.Release();
            return Status.Ok;
        }

        // Every number plan §7 gives a call, implemented or not.
        private static bool IsDefined(SyscallNumber number) => number switch
        {
            SyscallNumber.DebugPrint or SyscallNumber.DebugBreak or SyscallNumber.ThreadExit or SyscallNumber.Yield
                or SyscallNumber.Sleep => true,
            >= SyscallNumber.CapDuplicate and <= SyscallNumber.CapInfo => true,
            >= SyscallNumber.Call and <= SyscallNumber.NotifyWait => true,
            >= SyscallNumber.MemCreate and <= SyscallNumber.PagerBind => true,
            >= SyscallNumber.ProcessCreate and <= SyscallNumber.ThreadSetState => true,
            SyscallNumber.FutexWait or SyscallNumber.FutexWake => true,
            SyscallNumber.ExceptionPortBind or SyscallNumber.ExceptionReply => true,
            >= SyscallNumber.IrqBind and <= SyscallNumber.MsiConfigure => true,
            _ => false,
        };
    }
}
