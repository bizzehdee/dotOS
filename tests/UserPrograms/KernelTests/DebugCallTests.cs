using System.Runtime.InteropServices;
using System.Threading;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// ProcessThread and ProcessRead (#61), on this process itself and on an empty one it makes, and ProcessSetName's refusals
    /// (#125):
    /// - the walk finds a second thread by a number above the first's, and a thread that has exited no more;
    /// - the capability it gives suspends the thread, and carries no right but Manage;
    /// - memory comes back as it is, across pages; unmapped and kernel addresses, a bad length, and a capability without
    ///   Manage are refused;
    /// - a name with a space, too long or empty, and one given once a thread exists, are refused.
    /// </summary>
    internal static unsafe class DebugCallTests
    {
        private const ulong KernelAddress = 0xFFFF_FFFF_8000_0000;
        private const int Bytes = 3000;
        private static int s_stop;
        private static int s_exited;
        private static int s_ran;

        public static int Run()
        {
            var process = Kernel.InitialHandle(StartInfo.ProcessHandle);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var weak, process, (ulong)Rights.Duplicate) == Status.Ok, "debug-calls: CapDuplicate failed");
            ok &= Threads(process, weak) & Memory(process, weak) & Names(process);
            if (ok)
                Debug.Print("debug-calls: threads, memory and names were given and refused as they should be");
            return ok ? 0 : 1;
        }

        private static bool Threads(ulong process, ulong weak)
        {
            ProcessThreadInfo first, second;
            var ok = Kernel.Check(Next(process, 0, &first) == Status.Ok && first.Number != 0, "debug-calls: no first thread");
            var last = first.Number;
            while (Next(process, last, &second) == Status.Ok)
                last = second.Number;

            var worker = TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Worker, 0, out _, out _);
            ok &= Kernel.Check(worker != 0, "debug-calls: the worker did not start");
            ok &= Kernel.Check(Next(process, last, &second) == Status.Ok && second.Number > last, "debug-calls: the new thread was not found");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapInfo, out var info, second.Handle) == Status.Ok
                && (info & 0xFF) == (ulong)ObjectType.Thread && ((info >> 8) & 0xFF_FFFF) == (ulong)Rights.Manage, "debug-calls: the thread capability has other rights than Manage");

            // Suspended before it first ran, it would have no registers to read yet. Each step on its own, so that a failed one
            // never leaves the worker suspended.
            while (worker != 0 && Volatile.Read(ref s_ran) == 0)
                Kernel.Call(SyscallNumber.Yield, out _);
            ThreadRegisters registers;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadSuspend, out _, second.Handle) == Status.Ok, "debug-calls: the found thread was not suspended");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadGetState, out _, second.Handle, (ulong)&registers) == Status.Ok, "debug-calls: the found thread was not read");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadResume, out _, second.Handle) == Status.Ok, "debug-calls: the found thread was not resumed");

            Volatile.Write(ref s_stop, 1);
            while (Volatile.Read(ref s_exited) == 0)
                Kernel.Call(SyscallNumber.Yield, out _);
            ProcessThreadInfo gone;
            var status = Status.Ok;
            for (var i = 0; i < 1000 && status == Status.Ok; i++)
            {
                status = Next(process, last, &gone);
                if (status == Status.Ok)
                    Kernel.Call(SyscallNumber.CapClose, out _, gone.Handle);
                Kernel.Call(SyscallNumber.Yield, out _);
            }

            ok &= Kernel.Check(status == Status.NotFound, "debug-calls: an exited thread was still found");
            ok &= Kernel.Check(Next(weak, 0, &gone) == Status.MissingRights, "debug-calls: threads were given without Manage");
            ok &= Kernel.Check(Next(second.Handle, 0, &gone) == Status.WrongType, "debug-calls: a thread was taken for a process");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessThread, out _, process, 0, KernelAddress) == Status.InvalidAddress, "debug-calls: a kernel address was written");
            Kernel.Call(SyscallNumber.CapClose, out _, second.Handle);
            Kernel.Call(SyscallNumber.CapClose, out _, first.Handle);
            return ok;
        }

        private static bool Memory(ulong process, ulong weak)
        {
            // Two pages with an unmapped one after them.
            Kernel.Call(SyscallNumber.MemCreate, out var memory, 2);
            var pages = TestThreads.MapSomewhere(memory, TestThreads.ReadWrite);
            var ok = Kernel.Check(pages != 0, "debug-calls: no pages");
            if (!ok)
                return false;
            var end = pages + 2 * TestThreads.PageBytes;
            for (var i = 0; i < Bytes; i++)
                ((byte*)(end - Bytes))[i] = (byte)(i * 7);
            var buffer = stackalloc byte[Bytes];
            ok &= Kernel.Check(Read(process, end - Bytes, buffer, Bytes) == Status.Ok, "debug-calls: ProcessRead failed");
            var same = true;
            for (var i = 0; i < Bytes; i++)
                same &= buffer[i] == (byte)(i * 7);
            ok &= Kernel.Check(same, "debug-calls: ProcessRead gave other bytes");
            ok &= Kernel.Check(Read(process, end - 8, buffer, 16) == Status.InvalidAddress, "debug-calls: unmapped memory was read");
            ok &= Kernel.Check(Read(process, KernelAddress, buffer, 16) == Status.InvalidAddress, "debug-calls: kernel memory was read");
            ok &= Kernel.Check(Read(process, ulong.MaxValue - 4, buffer, 16) == Status.InvalidAddress, "debug-calls: a wrapping range was read");
            ok &= Kernel.Check(Read(process, pages, (byte*)KernelAddress, 16) == Status.InvalidAddress, "debug-calls: kernel memory was written");
            ok &= Kernel.Check(Read(process, pages, buffer, 0) == Status.InvalidArgument
                && Read(process, pages, buffer, DebugLimits.MaxReadBytes + 1) == Status.InvalidArgument, "debug-calls: a bad length was accepted");
            ok &= Kernel.Check(Read(weak, pages, buffer, 16) == Status.MissingRights, "debug-calls: memory was read without Manage");
            Kernel.Call(SyscallNumber.CapClose, out _, memory);
            return ok;
        }

        // On a process with no thread yet; and on this one, which has.
        private static bool Names(ulong process)
        {
            var handles = stackalloc ulong[2];
            var quota = new ProcessQuota { MemoryBytes = 256 * 1024, Threads = 1, Capabilities = 16, CpuWeight = 16 };
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, (ulong)&quota) == Status.Ok, "debug-calls: ProcessCreate failed");
            if (!ok)
                return false;
            ok &= Kernel.Check(Name(handles[0], "two words", 9) == Status.InvalidArgument, "debug-calls: a name with a space was accepted");
            ok &= Kernel.Check(Name(handles[0], "", 0) == Status.InvalidArgument, "debug-calls: an empty name was accepted");
            ok &= Kernel.Check(Name(handles[0], "a-name-of-thirty-two-characters!", 32) == Status.InvalidArgument, "debug-calls: a name of 32 characters was accepted");
            ok &= Kernel.Check(Name(handles[0], "a-name-of-31-characters-exactly", 31) == Status.Ok, "debug-calls: a name of 31 characters was refused");
            ok &= Kernel.Check(Name(process, "late", 4) == Status.InvalidArgument, "debug-calls: a running process was renamed");
            Kernel.Call(SyscallNumber.CapClose, out _, handles[1]);
            Kernel.Call(SyscallNumber.CapClose, out _, handles[0]);
            return ok;
        }

        private static Status Next(ulong process, ulong after, ProcessThreadInfo* info) =>
            Kernel.Call(SyscallNumber.ProcessThread, out _, process, after, (ulong)info);

        private static Status Read(ulong process, ulong address, byte* buffer, ulong length) =>
            Kernel.Call(SyscallNumber.ProcessRead, out _, process, address, (ulong)buffer, length);

        private static Status Name(ulong process, string name, ulong length)
        {
            var bytes = stackalloc byte[64];
            for (var i = 0; i < name.Length; i++)
                bytes[i] = (byte)name[i];
            return Kernel.Call(SyscallNumber.ProcessSetName, out _, process, (ulong)bytes, length);
        }

        [UnmanagedCallersOnly]
        private static void Worker(ulong unused)
        {
            Volatile.Write(ref s_ran, 1);
            Kernel.Call(SyscallNumber.Yield, out _);
            while (Volatile.Read(ref s_stop) == 0)
                Kernel.Call(SyscallNumber.Yield, out _);
            Volatile.Write(ref s_exited, 1);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }
    }
}
