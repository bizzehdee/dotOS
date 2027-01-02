using DotOS.Abi;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// ThreadStep and <see cref="DebuggedProcess.PrepareStep"/> (#194), on a child with two threads:
    /// - one goes through the same instructions many times, step by step, so that timer interrupts fall into some: plain ones, a branch not
    ///   taken and one taken, a system call, an atomic addition (on arm64 and riscv64 a loop that no trap may come into), and a fault. Every
    ///   address is compared, and the additions are counted;
    /// - the other counts, and stays where it is while it is suspended;
    /// - on x64 the first sets the trap flag itself before, which does nothing, and steps over the instructions that save and load it;
    /// - once nobody listens, a step ends in nothing and the thread runs on;
    /// - refused: this process's own thread, a running thread, and a capability without Manage.
    /// </summary>
    internal static unsafe class StepTests
    {
        private const ulong ChildCode = 0x0000_0000_1000_0000;
        private const ulong ChildData = 0x0000_0000_1100_0000;
        private const ulong CountAt = 128;
        private const ulong ReadExecute = (ulong)(Rights.Read | Rights.Execute);
        private const int Rounds = 200;
        private const int Looks = 500;

        // In the child's code: the first thread's way to the breakpoint at 0, and the second's loop.
        private const ulong Prologue = 0x40;
        private const ulong Loop = 0x80;

        // int3; nop; xor ecx, ecx; jne 0; je 9; nop; 9: syscall; lock inc qword [rbx]; pushfq; popfq; ud2
        // 40: pushfq; or dword [rsp], 0x100; popfq; nop; nop; jmp 0        80: inc dword [rdi]; jmp 80
        private static readonly ulong[] s_x64 =
        [
            0x0174_FA75_C931_90CC, 0x9C03_FF48_F005_0F90, 0x0B0F_9D, 0, 0, 0, 0, 0, 0x0000_0100_240C_819C, 0xB3EB_9090_9D, 0, 0, 0, 0, 0, 0, 0xFCEB_07FF,
        ];

        // brk #0; nop; cmp x19, x19; b.ne 0; b.eq 18; nop; 18: svc #0; 1c: ldxr x9, [x19]; add x9, x9, #1; stxr w10, x9, [x19]; cbnz w10, 1c;
        // cbz x19, 0; udf #0        40: b 0        80: ldr w1, [x0]; add w1, w1, #1; str w1, [x0]; b 80
        private static readonly ulong[] s_arm64 =
        [
            0xD503_201F_D420_0000, 0x54FF_FFA1_EB13_027F, 0xD503_201F_5400_0040, 0xC85F_7E69_D400_0001, 0xC80A_7E69_9100_0529, 0xB4FF_FEB3_35FF_FFAA, 0, 0,
            0x17FF_FFF0, 0, 0, 0, 0, 0, 0, 0, 0x1100_0421_B940_0001, 0x17FF_FFFD_B900_0001,
        ];

        // c.ebreak; c.nop; bne s1, s1, 0; beq s1, s1, e; c.nop; e: ecall; 12: lr.d a1, (s1); c.addi a1, 1; sc.d a2, a1, (s1); c.bnez a2, 12;
        // c.beqz s1, 0; 20: c.unimp        40: c.j 0        80: c.lw a1, 0(a0); c.addi a1, 1; c.sw a1, 0(a0); c.j 80
        private static readonly ulong[] s_riscv64 =
        [
            0xFE94_9EE3_0001_9002, 0x0073_0001_0094_8363, 0x0585_1004_B5AF_0000, 0xD0ED_FA7D_18B4_B62F, 0, 0, 0, 0, 0xB7C1, 0, 0, 0, 0, 0, 0, 0,
            0xBFED_C10C_0585_410C,
        ];

        // Where each step ends; the last is the instruction that faults.
        private static readonly ulong[] s_x64Stops = [0x2, 0x4, 0x6, 0x9, 0xB, 0xF, 0x10, 0x11];
        private static readonly ulong[] s_arm64Stops = [0x8, 0xC, 0x10, 0x18, 0x1C, 0x28, 0x2C, 0x30];
        private static readonly ulong[] s_riscv64Stops = [0x4, 0x8, 0xE, 0x12, 0x1C, 0x1E, 0x20];

        private static ushort Machine => TestThreads.Machine();

        private static bool CanStep => Machine != TestThreads.MachineRiscV;

        public static int Run()
        {
            var handles = stackalloc ulong[2];
            var quota = new ProcessQuota { MemoryBytes = 256 * 1024, Threads = 2, Capabilities = 16, CpuWeight = 64 };
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, (ulong)&quota) == Status.Ok, "debug-step: ProcessCreate failed");
            if (!ok)
                return 1;
            var child = handles[0];
            var port = Endpoint.Create(out var status);
            var process = new DebuggedProcess(new Capability(child));
            ok &= Kernel.Check(status == Status.Ok && process.SendFaultsTo(port) == Status.Ok, "debug-step: no exception port");
            ok &= Kernel.Check(Load(handles[1]), "debug-step: the child's memory could not be made");
            ok &= Kernel.Check(Start(child, Loop, ChildData + CountAt, out var counter), "debug-step: the counting thread did not start");
            ok = ok && Kernel.Check(Passes(process, 0), "debug-step: the thread does not count") && Refusals(counter) && StepSuspended(counter, port);

            uint before = 0;
            ok = ok && Kernel.Check(Kernel.Call(SyscallNumber.ThreadSuspend, out _, counter) == Status.Ok && Count(process, CountAt, out before), "debug-step: the counting thread was not suspended");
            ok = ok && Kernel.Check(Start(child, Prologue, 0, out var thread), "debug-step: the thread did not start") && Walk(process, thread, port);
            ok = ok && Kernel.Check(Count(process, CountAt, out var after) && after == before, "debug-step: the other thread ran");
            ok = ok && Kernel.Check(Count(process, 0, out var additions) && additions == Rounds, "debug-step: the atomic additions were not each done once");
            if (ok)
                ok = LetGo(process, before);
            Kernel.Call(SyscallNumber.ProcessKill, out _, child);
            if (ok)
                Debug.Print("debug-step: every step ended where it should, and nothing was left of them");
            return ok ? 0 : 1;
        }

        // Leaves the thread held in the fault at the end of the last round.
        private static bool Walk(DebuggedProcess process, ulong handle, Endpoint port)
        {
            var stops = Machine == TestThreads.MachineX64 ? s_x64Stops : Machine == TestThreads.MachineArm64 ? s_arm64Stops : s_riscv64Stops;

            // x64 reports the address after the breakpoint. The trap flag that the thread has set by then would have come first.
            var start = Machine == TestThreads.MachineX64 ? 1UL : Machine == TestThreads.MachineArm64 ? 4UL : 2UL;
            if (!Kernel.Check(FaultPort.Receive(port, out var kind, out var pc, out _, out _) == Status.Ok && kind == FaultKind.Breakpoint
                && (pc == ChildCode || pc == ChildCode + 1), "debug-step: the thread did not come to its breakpoint"))
                return false;
            if (!Kernel.Check(process.NextThread(1, out var thread) == Status.Ok && thread != null, "debug-step: the thread was not found"))
                return false;
            for (var round = 0; round < Rounds; round++)
            {
                if (!Kernel.Check(Prepare(handle, ChildCode + start), "debug-step: the registers were not set"))
                    return false;
                for (var i = 0; i < stops.Length; i++)
                {
                    if (!Step(process, thread, port, out kind, out pc))
                        return false;

                    // A store-exclusive may fail without a reason: then the branch after it goes back to the load.
                    if (i >= 2 && pc == ChildCode + stops[i - 2] && pc != ChildCode + stops[i])
                    {
                        i -= 2;
                        continue;
                    }

                    if (kind != FaultKind.Step || pc != ChildCode + stops[i])
                    {
                        Kernel.PrintHex("debug-step: expected", ChildCode + stops[i]);
                        Kernel.PrintHex("debug-step: stopped at", pc);
                        Kernel.PrintHex("debug-step: kind", (ulong)kind);
                        return false;
                    }
                }

                if (!Step(process, thread, port, out kind, out pc)
                    || !Kernel.Check(kind == FaultKind.Instruction && pc == ChildCode + stops[stops.Length - 1], "debug-step: the fault was not reported as one"))
                    return false;
            }

            return true;
        }

        private static bool Step(DebuggedProcess process, DebuggedThread thread, Endpoint port, out FaultKind kind, out ulong pc)
        {
            kind = FaultKind.Other;
            pc = 0;
            if (!Kernel.Check(process.PrepareStep(thread) == Status.Ok, "debug-step: a step was refused")
                || !Kernel.Check(FaultPort.Answer(end: false) == Status.Ok, "debug-step: the thread was not let go on")
                || !Kernel.Check(FaultPort.Receive(port, out kind, out pc, out _, out _) == Status.Ok, "debug-step: nothing came after a step"))
                return false;
            process.EndStep(ref kind, pc);
            return true;
        }

        // The registers that the instructions use: the system call's number (Yield), and the word to add to.
        private static bool Prepare(ulong thread, ulong pc)
        {
            ThreadRegisters registers;
            if (Kernel.Call(SyscallNumber.ThreadGetState, out _, thread, (ulong)&registers) != Status.Ok)
                return false;
            var number = Machine == TestThreads.MachineX64 ? 0 : Machine == TestThreads.MachineArm64 ? 8 : 17;
            var data = Machine == TestThreads.MachineX64 ? 3 : Machine == TestThreads.MachineArm64 ? 19 : 9;
            registers.General[number] = (ulong)SyscallNumber.Yield;
            registers.General[data] = ChildData;
            registers.ProgramCounter = pc;
            return Kernel.Call(SyscallNumber.ThreadSetState, out _, thread, (ulong)&registers) == Status.Ok;
        }

        // A step that is asked for while the thread is suspended, not held in a fault.
        private static bool StepSuspended(ulong counter, Endpoint port)
        {
            if (!CanStep)
                return true;
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ThreadSuspend, out _, counter) == Status.Ok
                && Kernel.Call(SyscallNumber.ThreadStep, out _, counter) == Status.Ok
                && Kernel.Call(SyscallNumber.ThreadResume, out _, counter) == Status.Ok, "debug-step: a suspended thread was not stepped");
            return ok && Kernel.Check(FaultPort.Receive(port, out var kind, out var pc, out _, out _) == Status.Ok && kind == FaultKind.Step
                && pc >= ChildCode + Loop && pc < ChildCode + Loop + 16 && FaultPort.Answer(end: false) == Status.Ok, "debug-step: a suspended thread's step was not reported");
        }

        // The first thread goes into the other's loop, with a step asked for that nobody hears of any more.
        private static bool LetGo(DebuggedProcess process, uint before)
        {
            if (!Kernel.Check(process.NextThread(1, out var thread) == Status.Ok, "debug-step: the thread was gone"))
                return false;
            ThreadRegisters registers;
            var words = thread.Registers();
            for (var i = 0; i < ThreadRegisters.Words; i++)
                ((ulong*)&registers)[i] = words[i];
            registers.ProgramCounter = ChildCode + Loop;
            registers.General[Machine == TestThreads.MachineX64 ? 5 : Machine == TestThreads.MachineArm64 ? 0 : 10] = ChildData + CountAt;
            var ok = Kernel.Check(!CanStep || process.PrepareStep(thread) == Status.Ok, "debug-step: the last step was refused");
            ok &= Kernel.Check(process.StopSendingFaults() == Status.Ok, "debug-step: the port was not taken away");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ExceptionReply, out _, ExceptionMessage.Resume, (ulong)&registers) == Status.Ok, "debug-step: the thread was not let go");
            return ok && Kernel.Check(Passes(process, before), "debug-step: the thread did not run on");
        }

        private static bool Refusals(ulong counter)
        {
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var weak, counter, (ulong)Rights.Duplicate) == Status.Ok, "debug-step: CapDuplicate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStep, out _, weak) == (CanStep ? Status.MissingRights : Status.NotImplemented), "debug-step: a step without Manage was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStep, out _, Kernel.InitialHandle(StartInfo.ThreadHandle)) == (CanStep ? Status.InvalidArgument : Status.NotImplemented),
                "debug-step: a step in this process was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStep, out _, counter) == (CanStep ? Status.WouldBlock : Status.NotImplemented), "debug-step: a step of a running thread was accepted");
            return ok;
        }

        private static bool Load(ulong space)
        {
            if (Kernel.Call(SyscallNumber.MemCreate, out var code, 1) != Status.Ok || Kernel.Call(SyscallNumber.MemCreate, out var data, 1) != Status.Ok)
                return false;
            var here = TestThreads.MapSomewhere(code, TestThreads.ReadWrite);
            if (here == 0)
                return false;
            var words = Machine == TestThreads.MachineX64 ? s_x64 : Machine == TestThreads.MachineArm64 ? s_arm64 : s_riscv64;
            for (var i = 0; i < words.Length; i++)
                ((ulong*)here)[i] = words[i];
            return Kernel.Call(SyscallNumber.MemUnmap, out _, code) == Status.Ok
                && Kernel.Call(SyscallNumber.MemMap, out _, code, ChildCode, ReadExecute, space) == Status.Ok
                && Kernel.Call(SyscallNumber.MemMap, out _, data, ChildData, TestThreads.ReadWrite, space) == Status.Ok;
        }

        // Its stack is the end of the data page; only x64's first thread uses it.
        private static bool Start(ulong process, ulong entry, ulong argument, out ulong thread) =>
            Kernel.Call(SyscallNumber.ThreadCreate, out thread, process, ChildCode + entry, ChildData + TestThreads.PageBytes, argument, 0) == Status.Ok
                && Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.Ok;

        private static bool Passes(DebuggedProcess process, uint count)
        {
            for (var i = 0; i < Looks; i++)
            {
                if (!Count(process, CountAt, out var now))
                    return false;
                if (now > count + 2)
                    return true;
                Thread.Sleep(10);
            }

            return false;
        }

        private static bool Count(DebuggedProcess process, ulong at, out uint count)
        {
            System.Span<byte> bytes = stackalloc byte[sizeof(uint)];
            var ok = process.Read(ChildData + at, bytes) == Status.Ok;
            count = (uint)(bytes[0] | bytes[1] << 8 | bytes[2] << 16 | bytes[3] << 24);
            return ok;
        }
    }
}
