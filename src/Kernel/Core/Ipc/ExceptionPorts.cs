using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// Exception ports (#41, plan §2 "Application API layers"): a fault in user mode goes as a message to a handler, which can
    /// resume the thread with changed registers. That is what POSIX signals, CoreCLR's null-reference and stack-overflow
    /// handling and debuggers build on. A thread's own port wins over its process's; with neither, or when the handler
    /// answers Kill or cannot answer (<see cref="Status.PeerDied"/>), the process is killed as before (#31).
    /// </summary>
    /// <remarks>
    /// The faulting thread makes a kernel-built Call on the port (<see cref="IpcCalls.CallFromKernel"/>), so it lends its
    /// scheduling entity and the handling runs in its time (#39). The message is <see cref="ExceptionMessage"/>'s, its buffer
    /// words the thread's <see cref="ThreadRegisters"/>. While it waits, its state can be read and written as for a suspended
    /// thread (<see cref="ThreadControl"/>). A binding holds the endpoint itself, not the capability it was made with.
    /// </remarks>
    internal static unsafe class ExceptionPorts
    {
        private static SpinLock s_lock;

        /// <summary>
        /// ExceptionPortBind(target, endpoint): binds the endpoint (a capability with Send, whose badge every exception message
        /// carries; 0 to unbind) as the port of a thread or a process (a capability with Manage).
        /// </summary>
        public static Status Bind(KernelThread self, ulong targetHandle, ulong endpointHandle)
        {
            var table = self.Process.Capabilities;
            var status = table.Lookup(targetHandle, ObjectType.None, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var thread = target as KernelThread;
            var process = target as Process;
            if ((thread == null || thread.Space == null) && process == null)
            {
                target.Release();
                return Status.WrongType;
            }

            Endpoint endpoint = null;
            ulong badge = 0;
            if (endpointHandle != 0)
            {
                status = table.Lookup(endpointHandle, ObjectType.Endpoint, Rights.Send, out var found, out _, out badge);
                if (status != Status.Ok)
                {
                    target.Release();
                    return status;
                }

                endpoint = (Endpoint)found;         // the binding keeps this reference
            }

            Endpoint previous;
            var state = SpinLock.Acquire(ref s_lock);
            if (thread != null)
            {
                previous = thread.ExceptionPort;
                thread.ExceptionPort = endpoint;
                thread.ExceptionBadge = badge;
            }
            else
            {
                previous = process.ExceptionPort;
                process.ExceptionPort = endpoint;
                process.ExceptionBadge = badge;
            }

            SpinLock.Release(ref s_lock, state);
            previous?.Release();
            target.Release();
            return Status.Ok;
        }

        /// <summary>
        /// From the trap dispatcher, for a fault in user mode, interrupts masked: sends it to the thread's port and waits for
        /// the answer. True when the handler resumed the thread, whose frame then holds the state to return with, or when it was a step
        /// (#194) and there is no handler.
        /// </summary>
        [KernelAllocates]
        public static bool Handle(TrapFrame* frame, in TrapInfo trap)
        {
            var thread = Scheduler.Current;
            var process = thread.Process;
            if (process == null)
                return false;

            var state = SpinLock.Acquire(ref s_lock);
            var endpoint = thread.ExceptionPort ?? process.ExceptionPort;
            var badge = thread.ExceptionPort != null ? thread.ExceptionBadge : process.ExceptionBadge;
            endpoint?.AddReference();
            SpinLock.Release(ref s_lock, state);
            if (endpoint == null)
                return trap.Kind == TrapKind.Step;

            IpcMessage message = default;
            message.Info = MessageInfo.Make(ExceptionMessage.Label, ExceptionMessage.Words, 0);
            message.Badge = badge;
            message.Words[ExceptionMessage.KindWord] = (ulong)Kind(trap.Kind);
            message.Words[ExceptionMessage.ProgramCounterWord] = trap.ProgramCounter;
            message.Words[ExceptionMessage.AddressWord] = trap.HasAddress ? trap.Address : 0;
            message.Words[ExceptionMessage.CodeWord] = trap.Code;

            thread.UserThreadPointer = HalContext.SaveUserThreadPointer(thread.UserThreadPointer);
            fixed (ThreadRegisters* registers = &thread.ExceptionState)
                HalTrap.ReadUserRegisters(frame, thread.UserThreadPointer, registers);
            state = SpinLock.Acquire(ref ThreadControl.Lock);
            thread.ExceptionStateSet = false;
            thread.InException = true;
            SpinLock.Release(ref ThreadControl.Lock, state);

            HalCpu.EnableInterrupts();
            var status = IpcCalls.CallFromKernel(thread, endpoint, message, out var reply);
            HalCpu.DisableInterrupts();
            endpoint.Release();

            // Out of the exception before the frame changes: ThreadGetState and ThreadSetState look under the same lock.
            // Nobody is left to answer for a step (#194), which is no fault: the thread goes on.
            var resume = status == Status.Ok ? MessageInfo.Label(reply.Info) == ExceptionMessage.Resume : trap.Kind == TrapKind.Step;
            state = SpinLock.Acquire(ref ThreadControl.Lock);
            thread.InException = false;
            if (resume && thread.ExceptionStateSet)
            {
                fixed (ThreadRegisters* registers = &thread.ExceptionState)
                    thread.PendingThreadPointer = HalTrap.WriteUserRegisters(frame, registers);
                thread.ThreadPointerPending = true;
            }

            thread.ExceptionStateSet = false;
            SpinLock.Release(ref ThreadControl.Lock, state);
            if (resume)
                ThreadControl.TakePendingThreadPointer(thread);
            return resume;
        }

        /// <summary>Unbinds a process's port once it has ended (#41), so its endpoint is not kept for nothing.</summary>
        public static void Forget(Process process)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var previous = process.ExceptionPort;
            process.ExceptionPort = null;
            SpinLock.Release(ref s_lock, state);
            previous?.Release();
        }

        private static ExceptionKind Kind(TrapKind kind) => kind switch
        {
            TrapKind.MemoryFault => ExceptionKind.MemoryFault,
            TrapKind.InvalidInstruction => ExceptionKind.InvalidInstruction,
            TrapKind.Breakpoint => ExceptionKind.Breakpoint,
            TrapKind.Step => ExceptionKind.Step,
            _ => ExceptionKind.Other,
        };
    }
}
