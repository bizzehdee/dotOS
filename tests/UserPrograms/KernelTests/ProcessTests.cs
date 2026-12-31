using System.Runtime.InteropServices;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// Process and thread creation (#115). <see cref="Threads"/> runs a second thread of its own on a stack from a memory
    /// object; <see cref="Spawn"/> builds a child from nothing: an empty process, a page of three instructions mapped into
    /// it, and a thread there that exits with 42.
    /// </summary>
    internal static unsafe class ProcessTests
    {
        private const ulong PageBytes = 4096;
        private const ulong StackPages = 4;
        private const ulong WorkerExitCode = 7;
        private const ulong ChildExitCode = 42;
        private const ulong FaultedBit = 8;
        private const ulong KilledExitCode = 0xFFFF_FFFF_FFFF_FFFF;     // the kernel's ProcessFaults.KilledExitCode
        private const ulong ChildCode = 0x0000_0000_1000_0000;
        private const ulong ReadWrite = (ulong)(Rights.Read | Rights.Write);
        private const ulong ReadExecute = (ulong)(Rights.Read | Rights.Execute);

        // ELF e_machine values (offset 18 of the header at the image base).
        private const ushort MachineX64 = 62;
        private const ushort MachineArm64 = 183;
        private const ushort MachineRiscV = 243;

        public static int Threads()
        {
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var done) == Status.Ok, "threads: NotificationCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var stack, StackPages) == Status.Ok, "threads: MemCreate failed");
            var stackLow = MapSomewhere(stack, ReadWrite, 0);
            ok &= Kernel.Check(stackLow != 0, "threads: the stack could not be mapped");
            if (!ok)
                return 1;

            // On x64 a function starts as if called: rsp 8 below a 16-byte boundary. arm64 and riscv64 keep sp 16-byte aligned.
            var top = stackLow + StackPages * PageBytes - (Machine() == MachineX64 ? 8UL : 0);
            var entry = (ulong)(delegate* unmanaged<ulong, void>)&Worker;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out var thread, 0, entry, top, done, Start.Info->ThreadPointer) == Status.Ok, "threads: ThreadCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out _, 0, 0xFFFF_FFFF_8000_0000, top, done, 0) == Status.InvalidAddress, "threads: a kernel entry was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.Ok, "threads: ThreadStart failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var bits, done) == Status.Ok && bits == 1, "threads: the worker did not signal");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.InvalidArgument, "threads: a thread started twice");
            Debug.Print(ok ? "threads: a second thread ran and signalled" : "threads: failed");
            return ok ? 0 : 1;
        }

        // The worker: signals bit 0 on the notification it was given, and exits (it has nowhere to return to).
        [UnmanagedCallersOnly]
        private static void Worker(ulong notification)
        {
            Kernel.Call(SyscallNumber.NotifySignal, out _, notification, 1);
            Kernel.Call(SyscallNumber.ThreadExit, out _, WorkerExitCode);
        }

        public static int Spawn()
        {
            var handles = stackalloc ulong[2];
            var quota = stackalloc ProcessQuota[1];
            quota->MemoryBytes = 256 * 1024;
            quota->Threads = 2;
            quota->Capabilities = 16;
            quota->CpuWeight = 64;
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var ended) == Status.Ok, "spawn: NotificationCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, 0xFFFF_FFFF_8000_0000, ended, 4, (ulong)quota) == Status.InvalidAddress, "spawn: a kernel handles pointer was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, ended, 4, (ulong)quota) == Status.Ok, "spawn: ProcessCreate failed");
            var child = handles[0];
            var space = handles[1];

            // Its code: ThreadExit(42) for this architecture, in a page mapped read-only here to check it, then moved there.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out _, 1, child) == Status.WrongType, "spawn: MemCreate near a process, which is no address space, was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out _, 1, 0xFFFF_FFFF) == Status.InvalidHandle, "spawn: MemCreate near a handle that is none was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var code, 1, space) == Status.Ok, "spawn: MemCreate near the child failed");
            var here = MapSomewhere(code, ReadWrite, 0);
            ok &= Kernel.Check(here != 0 && WriteExit((byte*)here), "spawn: no code for this architecture");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemProtect, out _, code, ReadExecute) == Status.Ok, "spawn: MemProtect to executable failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, code, ChildCode, ReadExecute, space) == Status.InvalidArgument, "spawn: a mapped object was mapped again");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemUnmap, out _, code) == Status.Ok, "spawn: MemUnmap failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, code, ChildCode, ReadExecute, space) == Status.Ok, "spawn: mapping into the child failed");

            // Refusals: no Manage, and a thread that never runs.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var weak, child, (ulong)Rights.Duplicate) == Status.Ok, "spawn: CapDuplicate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out _, weak, ChildCode, 0, 0, 0) == Status.MissingRights, "spawn: ThreadCreate without Manage was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapGrant, out _, weak, ended, (ulong)Rights.Signal) == Status.MissingRights, "spawn: CapGrant without Manage was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapGrant, out var granted, child, ended, (ulong)Rights.Signal) == Status.Ok && granted != 0, "spawn: CapGrant failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessExitStatus, out _, child) == Status.WouldBlock, "spawn: the child ended before it began");

            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out var thread, child, ChildCode, 0, 0, 0) == Status.Ok, "spawn: ThreadCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.Ok, "spawn: ThreadStart failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var bits, ended) == Status.Ok && bits == 4, "spawn: no notification that the child ended");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessExitStatus, out var exit, child) == Status.Ok && exit == ChildExitCode, "spawn: the child's exit code is wrong");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out _, child, ChildCode, 0, 0, 0) == Status.PeerDied, "spawn: a thread was created in an ended process");
            Debug.Print(ok ? "spawn: the child ran from an empty process and exited with 42" : "spawn: failed");
            ok &= SpawnFaulting(ended, quota);
            return ok ? 0 : 1;
        }

        // #40: a child whose only instruction is an undefined one is killed by the fault, and its supervisor told.
        private static bool SpawnFaulting(ulong ended, ProcessQuota* quota)
        {
            var handles = stackalloc ulong[2];
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, ended, FaultedBit, (ulong)quota) == Status.Ok, "spawn-fault: ProcessCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var code, 1) == Status.Ok, "spawn-fault: MemCreate failed");
            var here = MapSomewhere(code, ReadWrite, 0);
            ok &= Kernel.Check(here != 0 && WriteUndefined((byte*)here), "spawn-fault: no code for this architecture");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemUnmap, out _, code) == Status.Ok, "spawn-fault: MemUnmap failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, code, ChildCode, ReadExecute, handles[1]) == Status.Ok, "spawn-fault: mapping into the child failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out var thread, handles[0], ChildCode, 0, 0, 0) == Status.Ok, "spawn-fault: ThreadCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.Ok, "spawn-fault: ThreadStart failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var bits, ended) == Status.Ok && bits == FaultedBit, "spawn-fault: no notification that the child was killed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessExitStatus, out var exit, handles[0]) == Status.Ok && exit == KilledExitCode, "spawn-fault: the child's exit code is not the killed one");
            Debug.Print(ok ? "spawn: a child killed by a fault was reported to its supervisor" : "spawn-fault: failed");
            return ok;
        }

        // An undefined instruction: ud2, udf #0, or the all-zero illegal instruction.
        private static bool WriteUndefined(byte* code)
        {
            switch (Machine())
            {
                case MachineX64:
                    code[0] = 0x0F;
                    code[1] = 0x0B;
                    return true;
                case MachineArm64:
                case MachineRiscV:
                    *(uint*)code = 0;
                    return true;
                default:
                    return false;
            }
        }

        private static ushort Machine() => *(ushort*)(Start.Info->ImageBase + 18);

        // mov eax/x8/a7 = ThreadExit; mov edi/x0/a0 = 42; syscall/svc/ecall; then a trap, in case it returned.
        private static bool WriteExit(byte* code)
        {
            switch (Machine())
            {
                case MachineX64:
                    code[0] = 0xB8;                                    // mov eax, ThreadExit
                    *(uint*)(code + 1) = (uint)SyscallNumber.ThreadExit;
                    code[5] = 0xBF;                                    // mov edi, 42
                    *(uint*)(code + 6) = (uint)ChildExitCode;
                    code[10] = 0x0F;                                   // syscall
                    code[11] = 0x05;
                    code[12] = 0x0F;                                   // ud2
                    code[13] = 0x0B;
                    return true;
                case MachineArm64:
                    var a = (uint*)code;
                    a[0] = 0xD280_0008u | ((uint)SyscallNumber.ThreadExit << 5);     // movz x8, #ThreadExit
                    a[1] = 0xD280_0000u | ((uint)ChildExitCode << 5);                // movz x0, #42
                    a[2] = 0xD400_0001u;                                              // svc #0
                    a[3] = 0;                                                          // udf #0
                    return true;
                case MachineRiscV:
                    var r = (uint*)code;
                    r[0] = ((uint)SyscallNumber.ThreadExit << 20) | (17u << 7) | 0x13;  // addi a7, zero, ThreadExit
                    r[1] = ((uint)ChildExitCode << 20) | (10u << 7) | 0x13;             // addi a0, zero, 42
                    r[2] = 0x73;                                                         // ecall
                    r[3] = 0;                                                            // illegal
                    return true;
                default:
                    return false;
            }
        }

        // The first of a few addresses where the object fits in the given space (0: this one).
        private static ulong MapSomewhere(ulong memory, ulong protection, ulong space)
        {
            for (ulong candidate = 0x0000_0000_2000_0000; candidate < 0x0000_0000_4000_0000; candidate += 0x0400_0000)
            {
                if (Kernel.Call(SyscallNumber.MemMap, out _, memory, candidate, protection, space) == Status.Ok)
                    return candidate;
            }

            return 0;
        }
    }
}
