using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sched;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// A kernel thread (#23): its own 16 KiB stack (Core/Mm/KernelStacks), the stack pointer its last switch
    /// saved, and what the scheduler keeps for it (#26, <see cref="Entity"/>). Its FP/SIMD state lives on its
    /// stack (plan §21, 2026-12-17). Created, started, joined and freed through <see cref="Scheduler"/>; its
    /// fields change under the lock of the CPU it is on, or the join lock.
    /// </summary>
    internal sealed unsafe class KernelThread : KernelObject
    {
        // Written by HalContext.Switch through a pointer: a field, not a property.
        internal ulong SavedStackPointer;

        // The thread's log text up to its line end; CpuLocal.LogLine points here while it runs (#24).
        internal Debug.LogLine Line;

        public KernelThread(string name) => Name = name;

        public override ObjectType Type => ObjectType.Thread;

        // The last reference (Join's, then any capability's, #33) frees it; Join has made sure it is reaped by then.
        protected override void Unreferenced()
        {
            if (StackBase != 0)
                KernelStacks.Free(StackBase);      // created and never started
            if (OwnEntity != null)
                Kernel.Free(OwnEntity);            // never one it borrowed: an exit gives that back (#39)
            ExceptionPort?.Release();
            var process = Process;
            process?.Forget(this);
            Kernel.Free(this);
            process?.Release();                    // the reference Process.Adopt took
        }

        public string Name { get; }

        public ThreadState State { get; internal set; }

        /// <summary>The lowest address of its stack; 0 for the boot thread (Hal/Common/BootStack.S) and once freed.</summary>
        public ulong StackBase { get; internal set; }

        public delegate*<nint, void> Start { get; internal set; }

        public nint Argument { get; internal set; }

        /// <summary>The scheduler's state it was made with; null for a CPU's idle thread, which runs when nothing else can.</summary>
        public SchedEntity OwnEntity { get; internal set; }

        /// <summary>
        /// The entity it runs on now (#39): its own, one a caller lent it for a call, or null while it has lent its own (or a
        /// borrowed one) to a server. Its <see cref="SchedEntity.Cpu"/> always names the CPU this thread last ran on.
        /// </summary>
        public SchedEntity Entity { get; internal set; }

        /// <summary>How many times another thread took its CPU before it gave it up.</summary>
        public ulong Preemptions => OwnEntity == null ? 0 : (ulong)OwnEntity.Preemptions;

        /// <summary>One bit per CPU it may run on; the entity it runs on carries a copy (#39).</summary>
        public ulong Affinity { get; internal set; } = SchedEntity.AllCpus;

        /// <summary>One bit per CPU it has run on (#24).</summary>
        public ulong CpusRunOn { get; internal set; }

        /// <summary>A CPU's idle thread: never queued, run when nothing else is ready.</summary>
        public bool IsIdle => OwnEntity == null;

        /// <summary>
        /// A user thread's address space (#29); null for a kernel thread. A user thread runs in user mode from its
        /// first switch on, and enters the kernel only through traps, interrupts and syscalls.
        /// </summary>
        public AddressSpace Space { get; internal set; }

        public bool IsUser => Space != null;

        /// <summary>The process a user thread belongs to, if it was made for one (#31); its faults are recorded there.</summary>
        public Process Process { get; internal set; }

        // A user thread's TLS register while it is switched out, and where it first enters user mode.
        internal ulong UserThreadPointer;
        internal ulong UserEntry;
        internal ulong UserStack;
        internal ulong UserArgument;

        // Set (to 1) when the thread is to exit at its next return towards user mode (#29, #31).
        internal int ExitRequested;

        // IPC (#35): the registered buffer (a user address, 0 for none); what it is blocked on and where; the message it is
        // sending while queued, and the one delivered to it; the status its blocked call returns.
        internal ulong IpcBuffer;
        internal int IpcWaiting;
        internal Ipc.Endpoint IpcEndpoint;
        internal KernelThread IpcNext;
        internal bool IpcIsCall;
        internal Ipc.IpcMessage Outgoing;
        internal Ipc.IpcMessage Incoming;
        internal Status IpcStatus;

        // The one-shot reply (#35, #40), as a pair changed only under IpcCalls.ReplyLock: a server's ReplyTo is the caller its
        // reply goes to, and that caller's ReplyFrom is the server, so a caller waiting for a reply always has exactly one
        // thread that can answer it. ReplyAbandoned: the caller was taken away (it was killed), so the reply is dropped.
        internal KernelThread ReplyTo;
        internal KernelThread ReplyFrom;
        internal bool ReplyAbandoned;

        // Scheduling-context lending (#39). Lender: whose entity it runs on, given back on the reply. LendTo: the server its
        // entity goes to when it next blocks, which the next thread on that CPU publishes. LoanPending and LoanFrom: an entity
        // published to it that way, and LoanReady (1, released after them) saying so; it adopts the loan before it leaves its
        // IPC wait. Lender and LendTo change only under the lock of the CPU the thread is on or last ran on.
        internal KernelThread Lender;
        internal KernelThread LendTo;
        internal SchedEntity LoanPending;
        internal KernelThread LoanFrom;
        internal int LoanReady;

        // Set (to 1) by Scheduler.TryStart: a started thread holds a reference on itself until its stack is freed (#115).
        internal int StartedFlag;

        // The process reaper's queue link (#115).
        internal KernelThread NextDead;

        // Its process's list of threads, under the process's lock (#40), so that killing the process reaches every one.
        internal KernelThread ProcessNext;

        /// <summary>Its number in its process (#61): 1 for the first thread, then counting up; 0 without a process.</summary>
        internal ulong ProcessNumber;
        internal KernelThread ProcessPrevious;

        // Thread control (#41, ThreadControl), under its lock: the frame its last trap from user mode saved; how many
        // suspensions hold it; whether it is stopped on its way back to user mode (1), and a thread waiting for that; a TLS
        // register value to take on as it resumes (ThreadSetState).
        internal Hal.Contracts.TrapFrame* UserFrame;
        internal int SuspendCount;
        internal int Stopped;
        internal KernelThread SuspendWaiter;
        internal ulong PendingThreadPointer;
        internal bool ThreadPointerPending;

        // A debugger's step (#194, SingleStep).
        internal StepState Step;

        // Exception ports (#41, Ipc.ExceptionPorts): the port bound to it and that capability's badge; while it is in an
        // exception call, the state it reported, and the state the handler's ExceptionReply gave (ExceptionStateSet).
        // IpcKernelWords: its message's buffer words come from ExceptionState, not from its IPC buffer.
        internal Ipc.Endpoint ExceptionPort;
        internal ulong ExceptionBadge;
        internal bool InException;
        internal bool IpcKernelWords;
        internal DotOS.Abi.ThreadRegisters ExceptionState;
        internal bool ExceptionStateSet;

        // Futex waits (#41, Futex), under its lock: the word it waits on and whether it is still queued.
        internal AddressSpace FutexSpace;
        internal ulong FutexAddress;
        internal bool FutexQueued;
        internal KernelThread FutexNext;

        /// <summary>What a user thread passed to <c>ThreadExit</c> (#28); 0 otherwise.</summary>
        public ulong ExitCode { get; internal set; }

        // Sleeping: when it is due, and the next sleeper in its CPU's timer queue (earliest first).
        internal long WakeAt;
        internal KernelThread NextSleeper;

        // Join and wake (under the join lock or the thread's CPU lock): who waits for it to end, whether its stack
        // is freed, and a wake that came before it blocked.
        internal KernelThread Joiner;
        internal bool Reaped;
        internal bool WakePending;
    }
}
