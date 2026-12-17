using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Debug;
using DotKernel.Core.Threading;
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
                case SyscallNumber.CapDuplicate:
                    status = CapDuplicate(HalSyscall.Argument(frame, 0), HalSyscall.Argument(frame, 1), HalSyscall.Argument(frame, 2), out value);
                    break;
                case SyscallNumber.CapClose:
                    status = Table(out var closing) ? CapabilityTree.Close(closing, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.CapRevoke:
                    status = Table(out var revoking) ? CapabilityTree.Revoke(revoking, HalSyscall.Argument(frame, 0)) : Status.InvalidHandle;
                    break;
                case SyscallNumber.CapInfo:
                    status = CapInfo(HalSyscall.Argument(frame, 0), out value);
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

        // The calling process's capabilities; a thread with no process (a kernel test's) has none.
        private static bool Table(out CapabilityTable table)
        {
            table = Scheduler.Current.Process?.Capabilities;
            return table != null;
        }

        // CapInfo(handle): the object's type in bits 0-7 and the capability's rights from bit 8 (#33).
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
