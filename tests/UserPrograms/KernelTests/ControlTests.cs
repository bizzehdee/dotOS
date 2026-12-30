using System.Runtime.InteropServices;
using System.Threading;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// The kernel primitives for API subsystems (#41), each in a process of its own.
    /// <list type="bullet">
    /// <item><c>exception</c> (M7's exit criterion): the process catches its own null-pointer faults through exception ports
    /// and resumes. A second thread handles them: it is told the kind, the address and the registers, moves the pc to a
    /// recovery function and resumes. The first fault reaches the process's port, the second the thread's, which wins.</item>
    /// <item><c>suspend</c>: a spinning thread is suspended, read, redirected and resumed; suspensions nest; a blocked thread
    /// counts as stopped only once it is on its way back to user mode.</item>
    /// <item><c>futex</c>: wait and wake, a mismatch, a timeout, and refused addresses.</item>
    /// </list>
    /// </summary>
    internal static unsafe class ControlTests
    {
        private const ulong ProcessBadge = 0x50;
        private const ulong ThreadBadge = 0x7;
        private const ulong KernelAddress = 0xFFFF_FFFF_8000_0000;
        private const ulong FutexTimeout = 10_000_000;
        private const int Faults = 2;

        // Null, but a writable static, so the compiler cannot prove it and drop the read (as Init's crash test does).
        private static ulong s_nowhere = 0;

        private static ulong s_stage;
        private static ulong s_threadPort;
        private static bool s_reported;
        private static ulong s_badges;
        private static bool s_refused;
        private static ulong s_count;
        private static ulong s_isWaiting;
        private static ulong s_waitStatus;
        private static ulong s_done;       // futex: the waiter's notification

        public static int Exception()
        {
            var process = Kernel.InitialHandle(StartInfo.ProcessHandle);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var port) == Status.Ok, "exception: EndpointCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var processPort, port, (ulong)Rights.Send, ProcessBadge) == Status.Ok, "exception: CapDuplicate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out s_threadPort, port, (ulong)Rights.Send, ThreadBadge) == Status.Ok, "exception: CapDuplicate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ExceptionPortBind, out _, Kernel.InitialHandle(StartInfo.AddressSpaceHandle), processPort) == Status.WrongType,
                "exception: an address space was taken as a target");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ExceptionPortBind, out _, process, processPort) == Status.Ok, "exception: binding the process's port failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ExceptionReply, out _, ExceptionMessage.Resume, 0) == Status.InvalidArgument, "exception: a reply without an exception was accepted");
            ok &= Kernel.Check(TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Handler, port), "exception: the handler did not start");
            if (!ok)
                return 1;

            s_stage = 1;
            Fault();
            Debug.Print("exception: the fault was not caught");
            return 1;
        }

        // A read through a null pointer, which the handler turns into a call of Recovered.
        private static void Fault() => Volatile.Read(ref *(ulong*)s_nowhere);

        [UnmanagedCallersOnly]
        private static void Recovered()
        {
            if (s_stage == 1)
            {
                // The thread's own port wins from now on.
                s_stage = 2;
                Kernel.Call(SyscallNumber.ExceptionPortBind, out _, Kernel.InitialHandle(StartInfo.ThreadHandle), s_threadPort);
                Fault();
            }

            var ok = Kernel.Check(s_reported, "exception: the handler was not told the kind, the address and the registers");
            ok &= Kernel.Check(s_badges == (ProcessBadge << 8 | ThreadBadge), "exception: the faults did not reach the process's and then the thread's port");
            ok &= Kernel.Check(s_refused, "exception: a reply with a kernel pc was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemClone, out _) == Status.NotImplemented, "exception: MemClone is not reserved");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.PagerBind, out _) == Status.NotImplemented, "exception: PagerBind is not reserved");
            Debug.Print(ok ? "exception: two null-pointer faults caught through exception ports, and the thread resumed" : "exception: failed");
            Kernel.Call(SyscallNumber.ThreadExit, out _, ok ? 0UL : 1UL);
        }

        [UnmanagedCallersOnly]
        private static void Handler(ulong port)
        {
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer);
            var reported = true;
            for (var fault = 0; fault < Faults; fault++)
            {
                if (Ipc.Receive(port, out var message) != Status.Ok)
                    break;

                // The state follows the 4 register words, in the buffer. Everything is recorded before the reply resumes the
                // faulting thread, which reads it.
                var registers = *(ThreadRegisters*)buffer;
                reported &= MessageInfo.Label(message.Info) == ExceptionMessage.Label
                    && MessageInfo.Words(message.Info) == ExceptionMessage.Words
                    && message.Words[ExceptionMessage.KindWord] == (ulong)ExceptionKind.MemoryFault
                    && message.Words[ExceptionMessage.AddressWord] == 0
                    && message.Words[ExceptionMessage.ProgramCounterWord] == registers.ProgramCounter
                    && registers.StackPointer != 0;
                s_badges = (s_badges << 8) | message.Badge;
                s_reported = reported;

                var bad = registers;
                bad.ProgramCounter = KernelAddress;
                s_refused = Kernel.Call(SyscallNumber.ExceptionReply, out _, ExceptionMessage.Resume, (ulong)&bad) == Status.InvalidArgument;

                registers.ProgramCounter = (ulong)(delegate* unmanaged<void>)&Recovered;
                registers.StackPointer = TestThreads.StackTop(registers.StackPointer - 1024);
                Kernel.Call(SyscallNumber.ExceptionReply, out _, ExceptionMessage.Resume, (ulong)&registers);
            }

            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }

        public static int Suspend()
        {
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var done) == Status.Ok, "suspend: NotificationCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var never) == Status.Ok, "suspend: NotificationCreate failed");
            var spinner = TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Spinner, 0, out var low, out var top);
            ok &= Kernel.Check(spinner != 0, "suspend: the spinner did not start");
            if (!ok)
                return 1;
            while (Volatile.Read(ref s_count) == 0)
                Kernel.Call(SyscallNumber.Yield, out _);

            var self = Kernel.InitialHandle(StartInfo.ThreadHandle);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSuspend, out _, self) == Status.InvalidArgument, "suspend: a thread suspended itself");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadResume, out _, spinner) == Status.InvalidArgument, "suspend: a running thread was resumed");
            ThreadRegisters registers;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadGetState, out _, spinner, (ulong)&registers) == Status.WouldBlock, "suspend: a running thread's state was read");

            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSuspend, out _, spinner) == Status.Ok, "suspend: ThreadSuspend failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSuspend, out _, spinner) == Status.Ok, "suspend: a second ThreadSuspend failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadResume, out _, spinner) == Status.Ok, "suspend: ThreadResume failed");
            ok &= Kernel.Check(Stays(), "suspend: the spinner ran while suspended");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadGetState, out _, spinner, (ulong)&registers) == Status.Ok, "suspend: ThreadGetState failed");
            ok &= Kernel.Check(registers.StackPointer > low && registers.StackPointer <= top && registers.ProgramCounter != 0, "suspend: the state is not the spinner's");

            var bad = registers;
            bad.ProgramCounter = KernelAddress;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSetState, out _, spinner, (ulong)&bad) == Status.InvalidArgument, "suspend: a kernel pc was accepted");
            registers.ProgramCounter = (ulong)(delegate* unmanaged<ulong, void>)&Diverted;
            registers.StackPointer = TestThreads.StackTop(top);
            registers.General[FirstArgument()] = done;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSetState, out _, spinner, (ulong)&registers) == Status.Ok, "suspend: ThreadSetState failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadResume, out _, spinner) == Status.Ok, "suspend: the last ThreadResume failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var bits, done) == Status.Ok && bits == 1, "suspend: the diverted thread did not signal");

            // A thread blocked in the kernel counts as suspended at once, and stops only on its way back to user mode. Its
            // state can be read while it is blocked (#43, for the GC), but written only once it has stopped.
            var blocked = TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Blocked, never, out var blockedLow, out var blockedTop);
            ok &= Kernel.Check(blocked != 0, "suspend: the blocked thread did not start");
            ok &= Kernel.Check(SuspendInItsWait(blocked), "suspend: the thread did not come to its wait");
            if (!ok)
                return 1;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadGetState, out _, blocked, (ulong)&registers) == Status.Ok
                && registers.StackPointer > blockedLow && registers.StackPointer <= blockedTop, "suspend: a blocked thread's state was not readable");

            // Stopped on its way out of a syscall: its new state carries the notification in the fourth argument register,
            // rcx on x64, which a return through sysretq would have overwritten with the pc.
            registers.ProgramCounter = (ulong)(delegate* unmanaged<ulong, ulong, ulong, ulong, void>)&DivertedFourth;
            registers.StackPointer = TestThreads.StackTop(blockedTop);
            registers.General[FourthArgument()] = done;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSetState, out _, blocked, (ulong)&registers) == Status.WouldBlock, "suspend: a blocked thread's state was written");
            Kernel.Call(SyscallNumber.NotifySignal, out _, never, 1);
            var status = Status.WouldBlock;
            for (var i = 0; i < 100_000 && status == Status.WouldBlock; i++)
            {
                status = Kernel.Call(SyscallNumber.ThreadSetState, out _, blocked, (ulong)&registers);
                Kernel.Call(SyscallNumber.Yield, out _);
            }

            ok &= Kernel.Check(status == Status.Ok, "suspend: the woken thread did not stop");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadResume, out _, blocked) == Status.Ok, "suspend: resuming the woken thread failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out bits, done) == Status.Ok && bits == 4, "suspend: the woken thread did not keep its fourth argument");
            Debug.Print(ok ? "suspend: suspended, read, redirected and resumed; nested; a blocked thread read, and stopped on its way out" : "suspend: failed");
            return ok ? 0 : 1;
        }

        // Suspends the thread that runs Blocked once it waits. Before it first ran it has no registers yet, and one that is stopped on its way to the wait could be written.
        private static bool SuspendInItsWait(ulong thread)
        {
            ThreadRegisters registers;
            for (var i = 0; i < 100_000; i++)
            {
                if (Volatile.Read(ref s_isWaiting) != 0 && Kernel.Call(SyscallNumber.ThreadSuspend, out _, thread) == Status.Ok)
                {
                    if (Kernel.Call(SyscallNumber.ThreadGetState, out _, thread, (ulong)&registers) == Status.Ok
                        && Kernel.Call(SyscallNumber.ThreadSetState, out _, thread, (ulong)&registers) == Status.WouldBlock)
                        return true;
                    Kernel.Call(SyscallNumber.ThreadResume, out _, thread);
                }

                Kernel.Call(SyscallNumber.Yield, out _);
            }

            return false;
        }

        // Whether the spinner's counter stays still while this thread yields for a while.
        private static bool Stays()
        {
            var before = Volatile.Read(ref s_count);
            for (var i = 0; i < 1000; i++)
                Kernel.Call(SyscallNumber.Yield, out _);
            return Volatile.Read(ref s_count) == before;
        }

        // The register that carries a function's first argument: rdi (DWARF 5), x0, or a0 (x10).
        private static int FirstArgument() => TestThreads.Machine() switch
        {
            TestThreads.MachineX64 => 5,
            TestThreads.MachineRiscV => 10,
            _ => 0,
        };

        // The register that carries a function's fourth argument: rcx (DWARF 2), x3, or a3 (x13).
        private static int FourthArgument() => TestThreads.Machine() switch
        {
            TestThreads.MachineX64 => 2,
            TestThreads.MachineRiscV => 13,
            _ => 3,
        };

        [UnmanagedCallersOnly]
        private static void DivertedFourth(ulong first, ulong second, ulong third, ulong notification)
        {
            Kernel.Call(SyscallNumber.NotifySignal, out _, notification, 4);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }

        [UnmanagedCallersOnly]
        private static void Spinner(ulong unused)
        {
            while (true)
                Volatile.Write(ref s_count, Volatile.Read(ref s_count) + 1);
        }

        [UnmanagedCallersOnly]
        private static void Diverted(ulong notification)
        {
            Kernel.Call(SyscallNumber.NotifySignal, out _, notification, 1);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }

        // Waits on its notification; it is redirected (DivertedFourth) before it would go on.
        [UnmanagedCallersOnly]
        private static void Blocked(ulong notification)
        {
            Volatile.Write(ref s_isWaiting, 1);
            Kernel.Call(SyscallNumber.NotifyWait, out _, notification);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 1);
        }

        // kill-suspended: suspends a spinning thread and one blocked in NotifyWait, then reads through null, so the process
        // is killed with both suspensions held. The kernel must reclaim it cleanly.
        public static int KillWhileSuspending()
        {
            Kernel.Call(SyscallNumber.NotificationCreate, out var never);
            var spinner = TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Spinner, 0, out _, out _);
            var blocked = TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Blocked, never, out _, out _);
            for (var i = 0; i < 100; i++)
                Kernel.Call(SyscallNumber.Yield, out _);
            Kernel.Call(SyscallNumber.ThreadSuspend, out _, spinner);
            Kernel.Call(SyscallNumber.ThreadSuspend, out _, blocked);
            Kernel.Call(SyscallNumber.ThreadSuspend, out _, blocked);
            return *(int*)s_nowhere;
        }

        // suspend-stress: three raw threads wait on futexes with short timeouts, wake each other and yield, while this thread
        // suspends, reads and resumes each in turn as fast as it can, until the kernel's stop notification (initial
        // handle 3) arrives. Isolates the kernel's suspension paths from the collector, which uses them the same way.
        public static int SuspendStress()
        {
            var stop = Kernel.InitialHandle(3);
            var workers = stackalloc ulong[3];
            for (var i = 0; i < 3; i++)
            {
                workers[i] = TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&FutexWorker, (ulong)i, out _, out _);
                if (workers[i] == 0)
                    return Kernel.Check(false, "suspend-stress: a worker did not start") ? 0 : 1;
            }

            ThreadRegisters registers;
            ulong rounds = 0, reads = 0;
            while (Kernel.Call(SyscallNumber.NotifyWait, out _, stop, 1) == Status.WouldBlock)
            {
                for (var i = 0; i < 3; i++)
                {
                    Kernel.Call(SyscallNumber.ThreadSuspend, out _, workers[i]);
                    if (Kernel.Call(SyscallNumber.ThreadGetState, out _, workers[i], (ulong)&registers) == Status.Ok)
                        reads++;
                    Kernel.Call(SyscallNumber.ThreadResume, out _, workers[i]);
                }

                rounds++;
            }

            Volatile.Write(ref s_stressStop, 1);
            while (Volatile.Read(ref s_stressExited) < 3)
                Kernel.Call(SyscallNumber.Yield, out _);
            Kernel.PrintHex("suspend-stress: rounds", rounds);
            Kernel.PrintHex("suspend-stress: states read", reads);
            Debug.Print("suspend-stress: the kernel kept running");
            return 0;
        }

        private static uint s_stressWord;
        private static int s_stressStop;
        private static int s_stressExited;

        [UnmanagedCallersOnly]
        private static void FutexWorker(ulong index)
        {
            fixed (uint* word = &s_stressWord)
            {
                while (Volatile.Read(ref s_stressStop) == 0)
                {
                    Kernel.Call(SyscallNumber.FutexWait, out _, (ulong)word, Volatile.Read(ref *word), 200_000 * (index + 1));
                    Interlocked.Add(ref *(int*)word, 1);
                    Kernel.Call(SyscallNumber.FutexWake, out _, (ulong)word, 1);
                    Kernel.Call(SyscallNumber.Yield, out _);

                    // Memory-object churn, as the page heap's: create, map, touch, close (which unmaps across CPUs).
                    if (Kernel.Call(SyscallNumber.MemCreate, out var memory, 1 + index * 3) == Status.Ok)
                    {
                        var address = 0x0000_0001_0000_0000UL * (index + 1);
                        if (Kernel.Call(SyscallNumber.MemMap, out _, memory, address, TestThreads.ReadWrite) == Status.Ok)
                            *(ulong*)address = index;
                        Kernel.Call(SyscallNumber.CapClose, out _, memory);
                    }
                }
            }

            Interlocked.Add(ref s_stressExited, 1);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }

        public static int Futex()
        {
            var word = stackalloc uint[1];
            word[0] = 0;
            var address = (ulong)word;
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.FutexWait, out _, address, 1, 0) == Status.WouldBlock, "futex: a mismatch waited");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.FutexWait, out _, address, 0, FutexTimeout) == Status.TimedOut, "futex: the timeout did not end the wait");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.FutexWake, out var woken, address, 1) == Status.Ok && woken == 0, "futex: a wake found a waiter that was not there");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.FutexWait, out _, address + 2, 0, 0) == Status.InvalidArgument, "futex: a misaligned word was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.FutexWait, out _, KernelAddress, 0, 0) == Status.InvalidAddress, "futex: a kernel word was read");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.FutexWake, out _, KernelAddress, 1) == Status.InvalidAddress, "futex: a kernel word was woken");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out s_done) == Status.Ok, "futex: NotificationCreate failed");
            ok &= Kernel.Check(TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Waiter, address), "futex: the waiter did not start");
            if (!ok)
                return 1;

            // The waiter may not have queued yet: wake until one was there.
            woken = 0;
            for (var i = 0; i < 100_000 && woken == 0; i++)
            {
                Kernel.Call(SyscallNumber.FutexWake, out woken, address, 1);
                Kernel.Call(SyscallNumber.Yield, out _);
            }

            ok &= Kernel.Check(woken == 1, "futex: the wake did not find the waiter");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, s_done) == Status.Ok && s_waitStatus == (ulong)Status.Ok, "futex: the waiter's wait did not end with Ok");
            Debug.Print(ok ? "futex: woken, refused on a mismatch, timed out, and bad words refused" : "futex: failed");
            return ok ? 0 : 1;
        }

        [UnmanagedCallersOnly]
        private static void Waiter(ulong address)
        {
            s_waitStatus = (ulong)Kernel.Call(SyscallNumber.FutexWait, out _, address, 0, 0);
            Kernel.Call(SyscallNumber.NotifySignal, out _, s_done, 1);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }
    }
}
