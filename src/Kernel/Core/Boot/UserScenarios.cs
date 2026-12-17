using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // User address spaces and user threads (#29), with the user code in Hal/<Arch>/UserTest.S.
    // user-threads: two address spaces, each with four user threads that map their data at the same virtual
    //   addresses as the other space's, run for a second beside busy kernel threads, preempted, and each moved to
    //   a CPU it has not run on by pinning it there for 200 ms. Every thread must keep counting, see its own TLS register and never lose a register; each space's
    //   pages must hold its own counts. Then the threads exit and the spaces are destroyed. The whole round runs
    //   twice, and the second must end with exactly as many free frames as the first, and no ASID in use.
    // user-faults (#31): one process per fault kind (a read of an unmapped address and of a kernel address, a write to
    //   its own code, a jump to its data, an invalid and a privileged instruction, a breakpoint, a stack overflow):
    //   each must be killed with the expected cause while the kernel carries on. Run twice; the free-frame count after
    //   each round must match.
    // user-syscalls (#28): a user thread fills every register the syscall ABI keeps, yields through a syscall and
    //   checks them; prints through DebugPrint; makes calls that must fail with each status; and exits with 42.
    internal static unsafe class UserScenarios
    {
        private const ulong PageBytes = 4096;
        private const long Millisecond = 1_000_000;
        private const int Spaces = 2;
        private const int ThreadsPerSpace = 4;
        private const int ThreadCount = Spaces * ThreadsPerSpace;

        // The same virtual addresses in every space (the first 64 KiB stay unmapped, UserRange.Lowest).
        private const ulong CodeAddress = 0x0040_0000;
        private const ulong DataAddress = 0x0060_0000;
        private const ulong StackAddress = 0x0080_0000;
        private const ulong TlsOffset = 0x800;

        // Mapped in no test space.
        private const ulong UnmappedAddress = 0x1000_0000;

        // user-faults: a privileged instruction is an invalid instruction on arm64 and riscv64 and a #GP on x64.
        private const TrapKind AnyFault = (TrapKind)(-1);

        // What the user loop writes in its data page.
        private const int CountSlot = 0;
        private const int TlsSlot = 1;
        private const int ErrorSlot = 2;

        // What the syscalls routine reads from its data page (Hal/<Arch>/UserTest.S).
        private const int KernelAddressSlot = 0xF0 / 8;
        private const int TextLengthSlot = 0xF8 / 8;
        private const int TextOffset = 0x100;

        private static int s_stop;

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_user_test_layout")]
        private static extern UserTestLayout* Layout();

        public static void Threads()
        {
            if (Cpus.Count < 2)
                KernelStop.Fail("user-threads: needs at least two CPUs");

            HalCpu.EnableInterrupts();
            RunRound(report: false);
            var freeAfterFirst = PhysicalMemory.FreeFrames;
            RunRound(report: true);
            var freeAfterSecond = PhysicalMemory.FreeFrames;
            if (freeAfterSecond != freeAfterFirst)
            {
                KernelLog.Write("user-threads: free frames ");
                KernelLog.WriteDecimal(freeAfterFirst);
                KernelLog.Write(" after the first round, ");
                KernelLog.WriteDecimal(freeAfterSecond);
                KernelLog.WriteLine(" after the second");
                KernelStop.Fail("user-threads: frames leaked");
            }

            if (AddressSpace.AsidsInUse != 0)
                KernelStop.Fail("user-threads: an ASID is still in use");
            KernelLog.Write("user-threads: free frames equal after both rounds, ASIDs available ");
            KernelLog.WriteDecimal((ulong)HalMmu.AsidCount);
            KernelLog.WriteLine();
            KernelStop.Succeed();
        }

        public static void Faults()
        {
            HalCpu.EnableInterrupts();
            RunFaults(report: false);
            var freeAfterFirst = PhysicalMemory.FreeFrames;
            RunFaults(report: true);
            if (PhysicalMemory.FreeFrames != freeAfterFirst)
                KernelStop.Fail("user-faults: frames leaked");
            KernelLog.WriteLine("user-faults: 8 processes killed with the expected cause, kernel still running, free frames equal after both rounds");
            KernelStop.Succeed();
        }

        private static void RunFaults(bool report)
        {
            var layout = Layout();
            Fault("read-unmapped", layout->ReadOffset, UnmappedAddress, TrapKind.MemoryFault, MemoryAccess.Read, FaultReason.NotMapped, UnmappedAddress, UnmappedAddress + 1);
            Fault("read-kernel", layout->ReadOffset, (ulong)layout, TrapKind.MemoryFault, MemoryAccess.Read, FaultReason.Permission, (ulong)layout, (ulong)layout + 1);
            Fault("write-code", layout->WriteCodeOffset, 0, TrapKind.MemoryFault, MemoryAccess.Write, FaultReason.Permission, CodeAddress, CodeAddress + PageBytes);
            Fault("execute-data", layout->ExecuteOffset, DataAddress, TrapKind.MemoryFault, MemoryAccess.Execute, FaultReason.Permission, DataAddress, DataAddress + 1);
            Fault("invalid", layout->InvalidOffset, 0, TrapKind.InvalidInstruction, default, default, 0, 0);
            Fault("privileged", layout->PrivilegedOffset, 0, AnyFault, default, default, 0, 0);
            Fault("breakpoint", layout->BreakpointOffset, 0, TrapKind.Breakpoint, default, default, 0, 0);
            Fault("stack-overflow", layout->StackOffset, 0, TrapKind.MemoryFault, MemoryAccess.Write, FaultReason.NotMapped, StackAddress - PageBytes, StackAddress);
        }

        // Runs one fault in a process of its own and checks how it was killed: the trap kind, and for a memory fault the
        // access, the reason and that the address lies in [low, high).
        [KernelAllocates]
        private static void Fault(string name, ulong offset, ulong argument, TrapKind kind, MemoryAccess access, FaultReason reason, ulong low, ulong high)
        {
            var process = Process.TryCreate(name);
            if (process == null)
                KernelStop.Fail("user-faults: no process");
            MapTestImage(process.Space);
            var thread = Scheduler.CreateUser(name, process.Space, CodeAddress + offset, StackAddress + PageBytes, argument, 0);
            thread.Process = process;
            process.MainThread = thread;
            Scheduler.Start(thread);
            var code = Scheduler.Join(thread);

            var exit = process.Exit;
            var trap = exit.Trap;
            var expected = code == ProcessFaults.KilledExitCode && exit.End == ProcessEnd.Faulted
                && (kind == AnyFault ? trap.Kind is TrapKind.InvalidInstruction or TrapKind.Other or TrapKind.MemoryFault : trap.Kind == kind);
            if (expected && kind == TrapKind.MemoryFault)
                expected = trap.Access == access && trap.Reason == reason && trap.HasAddress && trap.Address >= low && trap.Address < high;
            if (!expected)
            {
                KernelLog.Write("user-faults: ");
                KernelLog.Write(name);
                KernelLog.WriteLine(" did not end with the expected fault");
                KernelStop.Fail("user-faults failed");
            }

            process.CloseAllCapabilities();
            process.Space.Destroy();
            process.Release();
        }

        public static void Syscalls()
        {
            HalCpu.EnableInterrupts();
            var space = CreateSpace(1);
            var data = UserPage(space, DataAddress);
            var text = "hello from user mode";
            for (var i = 0; i < text.Length; i++)
                data[TextOffset + i] = (byte)text[i];
            ((ulong*)data)[TextLengthSlot] = (ulong)text.Length;
            ((ulong*)data)[KernelAddressSlot] = (ulong)Layout();

            var thread = Scheduler.CreateUser("syscalls", space, CodeAddress + Layout()->SyscallsOffset, StackAddress + PageBytes, DataAddress, 0);
            Scheduler.Start(thread);
            var exitCode = Scheduler.Join(thread);

            var slots = (ulong*)data;
            KernelLog.Write("user-syscalls: ");
            KernelLog.WriteDecimal(slots[0]);
            KernelLog.Write(" registers changed across a syscall, statuses");
            for (var i = 1; i <= 8; i++)
            {
                KernelLog.Write(" ");
                KernelLog.WriteDecimal(slots[i]);
            }

            KernelLog.Write(", exit code ");
            KernelLog.WriteDecimal(exitCode);
            KernelLog.WriteLine();
            var expected = stackalloc ulong[] { 0, 1, 1, 2, 4, 4, 4, 3 };
            for (var i = 0; i < 8; i++)
            {
                if (slots[i + 1] != expected[i])
                    KernelStop.Fail("user-syscalls: a call returned the wrong status");
            }

            if (slots[0] != 0 || exitCode != 42)
                KernelStop.Fail("user-syscalls: failed");
            space.Destroy();
            KernelStop.Succeed();
        }

        [KernelAllocates]
        private static void RunRound(bool report)
        {
            var spaces = new AddressSpace[Spaces];
            var threads = new KernelThread[ThreadCount];
            var data = new ulong[ThreadCount];
            for (var s = 0; s < Spaces; s++)
                spaces[s] = CreateSpace((uint)(100 + s));

            for (var t = 0; t < ThreadCount; t++)
            {
                var space = spaces[t / ThreadsPerSpace];
                var dataAddress = DataAddress + (ulong)(t % ThreadsPerSpace) * PageBytes;
                var stack = StackAddress + (ulong)(t % ThreadsPerSpace) * PageBytes + PageBytes;
                data[t] = (ulong)UserPage(space, dataAddress);
                ((ulong*)(data[t] + TlsOffset))[0] = dataAddress + TlsOffset;   // the TLS block's self pointer
                threads[t] = Scheduler.CreateUser(
                    "user", space, CodeAddress + Layout()->LoopOffset, stack, dataAddress, dataAddress + TlsOffset);
            }

            // Bursty kernel threads, one per CPU, each with its own rhythm (spin 5 + 3i ms, sleep 5 + 2i ms): the user
            // threads are preempted, and CPUs keep falling idle and stealing them, which moves them between CPUs.
            s_stop = 0;
            var busy = new KernelThread[Cpus.Count];
            for (var i = 0; i < busy.Length; i++)
            {
                busy[i] = Scheduler.Create("busy", &Spin, i);
                Scheduler.Start(busy[i]);
            }

            for (var t = 0; t < ThreadCount; t++)
                Scheduler.Start(threads[t]);

            Scheduler.Sleep(400 * Millisecond);
            var halfway = stackalloc ulong[ThreadCount];
            for (var t = 0; t < ThreadCount; t++)
                halfway[t] = Slot(data[t], CountSlot);

            // Moves every user thread: pinned to a CPU it has not run on yet (searching from CPU t, to spread them), then
            // free again. Not merely one it is not queued on now: a thread can be queued on a CPU it has not reached.
            var pinnedFrom = stackalloc int[ThreadCount];
            var pinnedTo = stackalloc int[ThreadCount];
            for (var t = 0; t < ThreadCount; t++)
            {
                var ran = threads[t].CpusRunOn;
                pinnedFrom[t] = threads[t].Entity.Cpu;
                pinnedTo[t] = t % Cpus.Count;
                for (var k = 0; k < Cpus.Count; k++)
                {
                    var cpu = (t + k) % Cpus.Count;
                    if ((ran & (1UL << cpu)) == 0)
                    {
                        pinnedTo[t] = cpu;
                        break;
                    }
                }

                Scheduler.SetAffinity(threads[t], 1UL << pinnedTo[t]);
            }

            Scheduler.Sleep(200 * Millisecond);
            for (var t = 0; t < ThreadCount; t++)
                Scheduler.SetAffinity(threads[t], ~0UL);
            Scheduler.Sleep(400 * Millisecond);

            for (var t = 0; t < ThreadCount; t++)
            {
                var count = Slot(data[t], CountSlot);
                var expectedTls = DataAddress + (ulong)(t % ThreadsPerSpace) * PageBytes + TlsOffset;
                if (halfway[t] == 0 || count <= halfway[t])
                    Fail("user-threads: thread ", t, " stopped counting");
                if (Slot(data[t], TlsSlot) != expectedTls)
                    Fail("user-threads: thread ", t, " saw another TLS value");
                if (Slot(data[t], ErrorSlot) != 0)
                    Fail("user-threads: thread ", t, " lost a register");
            }

            // The same virtual address, two spaces: two frames.
            if (data[0] == data[ThreadsPerSpace])
                KernelStop.Fail("user-threads: two address spaces share a data frame");

            var lowest = Slot(data[0], CountSlot);
            for (var t = 1; t < ThreadCount; t++)
            {
                if (Slot(data[t], CountSlot) < lowest)
                    lowest = Slot(data[t], CountSlot);
            }

            ulong migrations = 0;
            for (var t = 0; t < ThreadCount; t++)
            {
                Scheduler.RequestExit(threads[t]);
                migrations += PopCount(threads[t].CpusRunOn) - 1;
                if (threads[t].Preemptions == 0)
                    Fail("user-threads: thread ", t, " was never preempted");
                if (PopCount(threads[t].CpusRunOn) < 2)
                {
                    KernelLog.Write("user-threads: thread ");
                    KernelLog.WriteDecimal((ulong)t);
                    KernelLog.Write(" queued on CPU ");
                    KernelLog.WriteDecimal((ulong)pinnedFrom[t]);
                    KernelLog.Write(" pinned to ");
                    KernelLog.WriteDecimal((ulong)pinnedTo[t]);
                    KernelLog.Write(", now on ");
                    KernelLog.WriteDecimal((ulong)threads[t].Entity.Cpu);
                    KernelLog.Write(", ran on ");
                    KernelLog.WriteHex(threads[t].CpusRunOn, 2);
                    KernelLog.Write(", state ");
                    KernelLog.WriteDecimal((ulong)threads[t].State);
                    KernelLog.WriteLine();
                    Fail("user-threads: thread ", t, " never ran on a second CPU");
                }
            }

            for (var t = 0; t < ThreadCount; t++)
                Scheduler.Join(threads[t]);
            Volatile.Write(ref s_stop, 1);
            for (var i = 0; i < busy.Length; i++)
                Scheduler.Join(busy[i]);
            for (var s = 0; s < Spaces; s++)
                spaces[s].Destroy();

            if (report)
            {
                KernelLog.Write("user-threads: 2 address spaces, 8 threads, lowest count ");
                KernelLog.WriteDecimal(lowest);
                KernelLog.Write(", extra CPUs run on ");
                KernelLog.WriteDecimal(migrations);
                KernelLog.WriteLine(", TLS and registers kept, spaces isolated");
            }

            Kernel.Free(busy);
            Kernel.Free(threads);
            Kernel.Free(data);
            Kernel.Free(spaces);
        }

        // A space with the test code at CodeAddress and, for each thread, a data page and a stack page.
        private static AddressSpace CreateSpace(uint owner)
        {
            var space = AddressSpace.TryCreate(owner);
            if (space == null)
                KernelStop.Fail("user: no address space");
            MapTestImage(space);
            return space;
        }

        private static void MapTestImage(AddressSpace space)
        {
            Check(space.MapZeroed(new VirtAddr(CodeAddress), 1, PageFlags.Read | PageFlags.Execute), "code");
            Check(space.MapZeroed(new VirtAddr(DataAddress), ThreadsPerSpace, PageFlags.Read | PageFlags.Write), "data");
            Check(space.MapZeroed(new VirtAddr(StackAddress), ThreadsPerSpace, PageFlags.Read | PageFlags.Write), "stack");

            var layout = Layout();
            var bytes = layout->End - layout->Start;
            if (bytes > PageBytes)
                KernelStop.Fail("user: the test code is larger than a page");
            var code = UserPage(space, CodeAddress);
            for (ulong i = 0; i < bytes; i++)
                code[i] = ((byte*)layout->Start)[i];
        }

        // The kernel's view of a user page, through the direct map.
        private static byte* UserPage(AddressSpace space, ulong address)
        {
            if (!space.Translate(new VirtAddr(address), out var frame, out _))
                KernelStop.Fail("user: a page is not mapped");
            return (byte*)PhysicalMemory.Map(frame);
        }

        private static ulong Slot(ulong page, int slot) => (ulong)HalCpu.LoadAcquire(ref ((long*)page)[slot]);

        private static void Check(MapResult result, string what)
        {
            if (result == MapResult.Mapped)
                return;
            KernelLog.Write("user: mapping the ");
            KernelLog.Write(what);
            KernelLog.WriteLine(" pages failed");
            KernelStop.Fail("user: a map failed");
        }

        private static void Spin(nint index)
        {
            while (HalCpu.LoadAcquire(ref s_stop) == 0)
            {
                var until = (long)Time.Clock.Nanoseconds + (5 + 3 * index) * Millisecond;
                while ((long)Time.Clock.Nanoseconds < until && HalCpu.LoadAcquire(ref s_stop) == 0)
                    HalCpu.SpinWaitHint();
                Scheduler.Sleep((5 + 2 * index) * Millisecond);
            }
        }

        private static ulong PopCount(ulong value)
        {
            ulong count = 0;
            for (; value != 0; value &= value - 1)
                count++;
            return count;
        }

        private static void Fail(string before, int index, string after)
        {
            KernelLog.Write(before);
            KernelLog.WriteDecimal((ulong)index);
            KernelLog.WriteLine(after);
            KernelStop.Fail("user-threads failed");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UserTestLayout
        {
            public ulong Start;
            public ulong End;
            public ulong LoopOffset;
            public ulong ReadOffset;
            public ulong SyscallsOffset;
            public ulong WriteCodeOffset;
            public ulong ExecuteOffset;
            public ulong InvalidOffset;
            public ulong PrivilegedOffset;
            public ulong BreakpointOffset;
            public ulong StackOffset;
        }
    }
}
