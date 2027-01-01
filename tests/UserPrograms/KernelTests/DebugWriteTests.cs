using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// ProcessWrite (#193), on a child whose three threads each count in a loop, on a machine with four CPUs:
    /// - a breakpoint written over the loop's jump while they run: once the call is back, each ends the round it was in, at most,
    ///   and comes to the exception port with the breakpoint's address;
    /// - a count changed meanwhile, and the jump put back: each goes on from where it was;
    /// - refused: without Manage, for this process itself, kernel and unmapped addresses, a bad length, and a thread's capability.
    /// </summary>
    internal static unsafe class DebugWriteTests
    {
        private const ulong KernelAddress = 0xFFFF_FFFF_8000_0000;
        private const ulong ChildCode = 0x0000_0000_1000_0000;
        private const ulong ChildData = 0x0000_0000_1100_0000;
        private const ulong CounterBytes = 64;
        private const ulong QuietNanoseconds = 20_000_000;
        private const uint Jumped = 0x4000_0000;
        private const int Threads = 3;
        private const int Looks = 500;
        private const ulong ReadExecute = (ulong)(Rights.Read | Rights.Execute);

        public static int Run()
        {
            var handles = stackalloc ulong[2];
            var quota = new ProcessQuota { MemoryBytes = 256 * 1024, Threads = Threads, Capabilities = 16, CpuWeight = 64 };
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, (ulong)&quota) == Status.Ok, "debug-write: ProcessCreate failed");
            if (!ok)
                return 1;
            var child = handles[0];
            ok &= Kernel.Check(Load(handles[1], out var jump, out var jumpBytes), "debug-write: the child's memory could not be made");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var port) == Status.Ok
                && Kernel.Call(SyscallNumber.ExceptionPortBind, out _, child, port) == Status.Ok, "debug-write: no exception port");
            ulong thread = 0;
            for (ulong i = 0; i < Threads; i++)
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out thread, child, ChildCode, 0, ChildData + i * CounterBytes, 0) == Status.Ok
                    && Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.Ok, "debug-write: a thread did not start");
            ok &= Kernel.Check(ok && AllPass(child, 0), "debug-write: the threads do not count");
            if (ok)
                ok = Refusals(child, thread, jump) & Breakpoint(child, port, jump, jumpBytes);
            Kernel.Call(SyscallNumber.ProcessKill, out _, child);
            if (ok)
                Debug.Print("debug-write: three running threads stopped at a breakpoint and went on without it");
            return ok ? 0 : 1;
        }

        private static bool Breakpoint(ulong child, ulong port, ulong jump, ulong jumpBytes)
        {
            uint original = 0;
            var trap = BreakInstruction();
            var ok = Kernel.Check(Read(child, jump, (byte*)&original, jumpBytes) == Status.Ok, "debug-write: the jump could not be read");
            ok &= Kernel.Check(Write(child, jump, (byte*)&trap, jumpBytes) == Status.Ok, "debug-write: the breakpoint could not be written");
            var after = stackalloc uint[Threads];
            var later = stackalloc uint[Threads];
            ok &= Kernel.Check(Counts(child, after), "debug-write: the counts could not be read");
            Kernel.Call(SyscallNumber.Sleep, out _, QuietNanoseconds);
            ok &= Kernel.Check(Counts(child, later), "debug-write: the counts could not be read again");
            for (var i = 0; i < Threads; i++)
                ok &= Kernel.Check(later[i] - after[i] <= 1, "debug-write: a CPU went on with the old instruction");

            var changed = Jumped;
            ok &= Kernel.Check(Write(child, ChildData + CounterBytes, (byte*)&changed, sizeof(uint)) == Status.Ok, "debug-write: the count could not be changed");
            later[1] = Jumped;

            // All three wait at the port or in front of it: the jump is back before the first goes on.
            ok &= Kernel.Check(Write(child, jump, (byte*)&original, jumpBytes) == Status.Ok, "debug-write: the jump could not be put back");
            if (!ok)
                return false;
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer);
            for (var i = 0; i < Threads; i++)
            {
                if (!Kernel.Check(Ipc.Receive(port, out var message) == Status.Ok, "debug-write: no exception came"))
                    return false;

                // x64 reports the address after the breakpoint.
                var registers = *(ThreadRegisters*)buffer;
                ok &= Kernel.Check(message.Words[ExceptionMessage.KindWord] == (ulong)ExceptionKind.Breakpoint
                    && registers.ProgramCounter == jump + (IsX64 ? 1UL : 0), "debug-write: the exception is not the breakpoint's");
                registers.ProgramCounter = jump;
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.ExceptionReply, out _, ExceptionMessage.Resume, (ulong)&registers) == Status.Ok, "debug-write: a thread was not resumed");
            }

            for (var i = 0; i < Threads; i++)
                ok &= Kernel.Check(Passes(child, i, later[i]), "debug-write: a thread did not go on from its count");
            return ok;
        }

        private static bool Refusals(ulong child, ulong thread, ulong jump)
        {
            var bytes = stackalloc byte[16];
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var weak, child, (ulong)Rights.Duplicate) == Status.Ok, "debug-write: CapDuplicate failed");
            ok &= Kernel.Check(Write(weak, jump, bytes, 1) == Status.MissingRights, "debug-write: memory was written without Manage");
            ok &= Kernel.Check(Write(thread, jump, bytes, 1) == Status.WrongType, "debug-write: a thread was taken for a process");
            ok &= Kernel.Check(Write(Kernel.InitialHandle(StartInfo.ProcessHandle), (ulong)bytes, bytes, 1) == Status.InvalidArgument, "debug-write: a process wrote to itself");
            ok &= Kernel.Check(Write(child, KernelAddress, bytes, 16) == Status.InvalidAddress, "debug-write: kernel memory was written");
            ok &= Kernel.Check(Write(child, ulong.MaxValue - 4, bytes, 16) == Status.InvalidAddress, "debug-write: a wrapping range was written");
            ok &= Kernel.Check(Write(child, ChildData + TestThreads.PageBytes, bytes, 16) == Status.InvalidAddress, "debug-write: unmapped memory was written");
            ok &= Kernel.Check(Write(child, ChildData + 1024, (byte*)KernelAddress, 16) == Status.InvalidAddress, "debug-write: kernel memory was copied");
            ok &= Kernel.Check(Write(child, ChildData, bytes, 0) == Status.InvalidArgument
                && Write(child, ChildData, bytes, DebugLimits.MaxWriteBytes + 1) == Status.InvalidArgument, "debug-write: a bad length was accepted");
            return ok;
        }

        // The loop in a page that the child may only run, and the counts in one it may write.
        private static bool Load(ulong space, out ulong jump, out ulong jumpBytes)
        {
            jump = 0;
            jumpBytes = 0;
            if (Kernel.Call(SyscallNumber.MemCreate, out var code, 1) != Status.Ok || Kernel.Call(SyscallNumber.MemCreate, out var data, 1) != Status.Ok)
                return false;
            var here = TestThreads.MapSomewhere(code, TestThreads.ReadWrite);
            if (here == 0)
                return false;
            jump = ChildCode + WriteLoop((byte*)here, out jumpBytes);
            return Kernel.Call(SyscallNumber.MemUnmap, out _, code) == Status.Ok
                && Kernel.Call(SyscallNumber.MemMap, out _, code, ChildCode, ReadExecute, space) == Status.Ok
                && Kernel.Call(SyscallNumber.MemMap, out _, data, ChildData, TestThreads.ReadWrite, space) == Status.Ok;
        }

        // Adds 1 to the word its argument points at, for ever. Gives where the jump back is, and the bytes a breakpoint takes.
        private static ulong WriteLoop(byte* code, out ulong jumpBytes)
        {
            var words = (uint*)code;
            if (IsX64)
            {
                jumpBytes = 1;
                words[0] = 0xFCEB_07FF;         // inc dword [rdi]; jmp back
                return 2;
            }

            jumpBytes = 4;
            if (TestThreads.Machine() == TestThreads.MachineArm64)
            {
                words[0] = 0xB940_0001;         // ldr w1, [x0]
                words[1] = 0x1100_0421;         // add w1, w1, #1
                words[2] = 0xB900_0001;         // str w1, [x0]
                words[3] = 0x17FF_FFFD;         // b back
            }
            else
            {
                words[0] = 0x0005_2583;         // lw a1, 0(a0)
                words[1] = 0x0015_8593;         // addi a1, a1, 1
                words[2] = 0x00B5_2023;         // sw a1, 0(a0)
                words[3] = 0xFF5F_F06F;         // j back
            }

            return 12;
        }

        // int3, brk #0, or ebreak.
        private static uint BreakInstruction() => IsX64 ? 0xCCu : TestThreads.Machine() == TestThreads.MachineArm64 ? 0xD420_0000u : 0x0010_0073u;

        private static bool IsX64 => TestThreads.Machine() == TestThreads.MachineX64;

        private static bool AllPass(ulong child, uint count)
        {
            for (var i = 0; i < Threads; i++)
            {
                if (!Passes(child, i, count))
                    return false;
            }

            return true;
        }

        // Within a few seconds, more than a few rounds past the count.
        private static bool Passes(ulong child, int thread, uint count)
        {
            var now = stackalloc uint[Threads];
            for (var i = 0; i < Looks; i++)
            {
                if (!Counts(child, now))
                    return false;
                if (now[thread] > count + 2)
                    return true;
                Kernel.Call(SyscallNumber.Sleep, out _, QuietNanoseconds / 2);
            }

            return false;
        }

        private static bool Counts(ulong child, uint* counts)
        {
            for (ulong i = 0; i < Threads; i++)
            {
                if (Read(child, ChildData + i * CounterBytes, (byte*)(counts + i), sizeof(uint)) != Status.Ok)
                    return false;
            }

            return true;
        }

        private static Status Read(ulong process, ulong address, byte* buffer, ulong length) =>
            Kernel.Call(SyscallNumber.ProcessRead, out _, process, address, (ulong)buffer, length);

        private static Status Write(ulong process, ulong address, byte* buffer, ulong length) =>
            Kernel.Call(SyscallNumber.ProcessWrite, out _, process, address, (ulong)buffer, length);
    }
}
