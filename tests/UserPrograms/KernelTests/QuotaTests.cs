using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// Quotas (#38), run in a process the kernel starts with a small root quota (16 MiB, 16 threads, 256 capabilities).
    /// Runaway memory, thread and endpoint creation is refused at the limit and leaves nothing behind once closed; a child's
    /// threads, capabilities and weight come out of this one's exactly and go back when the child is gone; of its memory only
    /// the guarantee is set aside (#257).
    /// </summary>
    internal static unsafe class QuotaTests
    {
        private const ulong RootMemory = 16UL * 1024 * 1024;
        private const ulong RootThreads = 16;
        private const ulong RootCapabilities = 256;
        private const ulong RootWeight = 1024;
        private const ulong ObjectPages = 64;
        private const ulong ObjectCharge = ObjectPages * 4096 + ObjectPages * 8 + 256;      // Charges.MemoryObject
        private const ulong NowhereCode = 0x0000_0000_1000_0000;
        private const int MaxHandles = 256;

        public static int Run()
        {
            var start = stackalloc QuotaInfo[1];
            var now = stackalloc QuotaInfo[1];
            var handles = stackalloc ulong[MaxHandles];
            var ok = Kernel.Check(Get(0, start), "quota: QuotaGet failed");
            ok &= Kernel.Check(start->MemoryLimit == RootMemory && start->ThreadLimit == RootThreads && start->CapabilityLimit == RootCapabilities
                && start->CpuWeight == RootWeight && start->ThreadsUsed == 1 && start->MemoryUsed > 0, "quota: the root quota is not the one the kernel gave");

            // Runaway memory: refused once the next object would not fit.
            var count = 0;
            var status = Status.Ok;
            while (count < MaxHandles && (status = Kernel.Call(SyscallNumber.MemCreate, out handles[count], ObjectPages)) == Status.Ok)
                count++;
            Get(0, now);
            ok &= Kernel.Check(status == Status.QuotaExceeded && count > 32, "quota: runaway memory was not refused at the limit");
            ok &= Kernel.Check(now->MemoryUsed <= now->MemoryLimit && now->MemoryLimit - now->MemoryUsed < ObjectCharge, "quota: memory stopped short of the limit");
            ok &= CloseAll(handles, count) && Same(start, "memory");

            // Runaway threads (never started): refused at the thread limit.
            count = 0;
            while (count < MaxHandles && (status = Kernel.Call(SyscallNumber.ThreadCreate, out handles[count], 0, NowhereCode, 0, 0, 0)) == Status.Ok)
                count++;
            ok &= Kernel.Check(status == Status.QuotaExceeded && (ulong)count == RootThreads - start->ThreadsUsed, "quota: runaway threads were not refused at the limit");
            ok &= CloseAll(handles, count) && Same(start, "threads");

            // Runaway endpoints: refused at the capability limit.
            count = 0;
            while (count < MaxHandles && (status = Kernel.Call(SyscallNumber.EndpointCreate, out handles[count])) == Status.Ok)
                count++;
            ok &= Kernel.Check(status == Status.QuotaExceeded && (ulong)count == RootCapabilities - start->CapabilitiesUsed, "quota: runaway endpoints were not refused at the limit");
            ok &= CloseAll(handles, count) && Same(start, "endpoints");

            ok &= PageTables(start);
            ok &= Hierarchy(start);
            ok &= Guarantees(start);
            Debug.Print(ok ? "quota: runaway memory, threads and endpoints refused; a child's quota carved and returned" : "quota: failed");
            return ok ? 0 : 1;
        }

        private static bool Hierarchy(QuotaInfo* start)
        {
            var quota = stackalloc ProcessQuota[1];
            var handles = stackalloc ulong[2];
            var now = stackalloc QuotaInfo[1];
            quota->MemoryBytes = 1024 * 1024;
            quota->Threads = 2;
            quota->Capabilities = 16;
            quota->CpuWeight = 100;

            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, (ulong)quota) == Status.Ok, "quota: ProcessCreate failed");
            var child = handles[0];
            var space = handles[1];
            Get(0, now);
            ok &= Kernel.Check(now->MemoryLimit == start->MemoryLimit && now->MemoryUsed > start->MemoryUsed
                && now->ThreadLimit == start->ThreadLimit - quota->Threads && now->CapabilityLimit == start->CapabilityLimit - quota->Capabilities
                && now->CpuWeight == start->CpuWeight - quota->CpuWeight, "quota: the child's quota did not come out of this one exactly");
            ok &= Kernel.Check(Get(child, now) && now->MemoryLimit == quota->MemoryBytes && now->ThreadLimit == quota->Threads
                && now->CapabilityLimit == quota->Capabilities && now->CpuWeight == quota->CpuWeight && now->ThreadsUsed == 0, "quota: the child's QuotaGet is wrong");

            // The child pays for what is mapped into it and for its threads.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var big, 512) == Status.Ok, "quota: MemCreate(512) failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, big, NowhereCode, (ulong)Rights.Read, space) == Status.QuotaExceeded, "quota: the child was given more memory than its quota");
            var firstStatus = Kernel.Call(SyscallNumber.ThreadCreate, out var first, child, NowhereCode, 0, 0, 0);
            var secondStatus = Kernel.Call(SyscallNumber.ThreadCreate, out var second, child, NowhereCode, 0, 0, 0);
            ok &= Kernel.Check(firstStatus == Status.Ok && secondStatus == Status.Ok, "quota: the child's two threads were refused");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ThreadCreate, out _, child, NowhereCode, 0, 0, 0) == Status.QuotaExceeded, "quota: the child got a third thread");

            // More than this process has left.
            quota->MemoryBytes = RootMemory + 1;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, (ulong)quota) == Status.QuotaExceeded, "quota: an over-carve was accepted");
            quota->MemoryBytes = 0;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, (ulong)quota) == Status.InvalidArgument, "quota: an empty quota was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)handles, 0, 0, 0) == Status.InvalidArgument, "quota: no quota was accepted");

            // Gone, never having run: everything comes back.
            var all = stackalloc ulong[5];
            all[0] = first;
            all[1] = second;
            all[2] = big;
            all[3] = child;
            all[4] = space;
            ok &= CloseAll(all, 5) && Same(start, "the child");
            return ok;
        }

        // A ceiling sets nothing aside, a guarantee does, and no one else gets to it.
        private static bool Guarantees(QuotaInfo* start)
        {
            const ulong guaranteed = 4 * 1024 * 1024;
            var quota = stackalloc ProcessQuota[1];
            var first = stackalloc ulong[2];
            var second = stackalloc ulong[2];
            var before = stackalloc QuotaInfo[1];
            var now = stackalloc QuotaInfo[1];
            *quota = new ProcessQuota { MemoryBytes = RootMemory, Threads = 2, Capabilities = 16, CpuWeight = 16, MemoryHeadroom = ulong.MaxValue };
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)first, 0, 0, (ulong)quota) == Status.Ok, "quota: a child with a headroom was refused");
            Get(0, before);
            ok &= Kernel.Check(Get(first[0], now) && now->MemoryAvailable == 0 && now->MemoryGuaranteed == 0, "quota: a child without room for its headroom may take memory");
            ok &= Kernel.Check(before->MemoryAvailable > start->MemoryAvailable - guaranteed, "quota: a ceiling set memory aside");

            quota->MemoryHeadroom = 0;
            quota->MemoryGuaranteed = guaranteed;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)second, 0, 0, (ulong)quota) == Status.Ok, "quota: a guarantee was refused");
            Get(0, now);
            ok &= Kernel.Check(now->MemoryAvailable <= before->MemoryAvailable - guaranteed, "quota: a guarantee set nothing aside");

            // This process takes all that it can, and the child's part is still there.
            var handles = stackalloc ulong[MaxHandles];
            var count = 0;
            while (count < MaxHandles && Kernel.Call(SyscallNumber.MemCreate, out handles[count], ObjectPages) == Status.Ok)
                count++;
            ok &= Kernel.Check(count > 16 && Get(second[0], now) && now->MemoryAvailable >= guaranteed && now->MemoryGuaranteed == guaranteed, "quota: another took what was guaranteed");

            quota->MemoryBytes = guaranteed - 1;
            var refused = stackalloc ulong[2];
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.ProcessCreate, out _, (ulong)refused, 0, 0, (ulong)quota) == Status.InvalidArgument, "quota: more guaranteed than allowed was accepted");
            ok &= CloseAll(handles, count) && CloseAll(first, 2) && CloseAll(second, 2);
            return ok && Same(start, "the guarantees");
        }

        // Page tables are charged as a mapping makes them and refunded as an unmap frees them. Far from everything else
        // (ASLR may have put something at the first candidate), so the mapping needs tables of its own.
        private static bool PageTables(QuotaInfo* start)
        {
            var created = stackalloc QuotaInfo[1];
            var now = stackalloc QuotaInfo[1];
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var page, 1) == Status.Ok, "quota: MemCreate(1) failed");
            Get(0, created);
            var mapped = false;
            for (ulong candidate = 0x0000_0030_0000_0000; candidate < 0x0000_0038_0000_0000 && !mapped; candidate += 0x0000_0000_4000_0000)
                mapped = Kernel.Call(SyscallNumber.MemMap, out _, page, candidate, (ulong)Rights.Read, 0) == Status.Ok;
            Get(0, now);
            ok &= Kernel.Check(mapped && now->MemoryUsed > created->MemoryUsed, "quota: a mapping's page tables were not charged");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemUnmap, out _, page) == Status.Ok, "quota: MemUnmap failed");
            Get(0, now);
            ok &= Kernel.Check(now->MemoryUsed == created->MemoryUsed, "quota: an unmap's page tables were not refunded");
            var handle = stackalloc ulong[1];
            handle[0] = page;
            return ok && CloseAll(handle, 1) && Same(start, "page tables");
        }

        private static bool Get(ulong process, QuotaInfo* info) =>
            Kernel.Call(SyscallNumber.QuotaGet, out _, process, (ulong)info) == Status.Ok;

        private static bool CloseAll(ulong* handles, int count)
        {
            var ok = true;
            for (var i = 0; i < count; i++)
                ok &= Kernel.Call(SyscallNumber.CapClose, out _, handles[i]) == Status.Ok;
            return Kernel.Check(ok, "quota: closing a handle failed");
        }

        // Every part back where it started.
        private static bool Same(QuotaInfo* start, string after)
        {
            var now = stackalloc QuotaInfo[1];
            Get(0, now);
            var same = now->MemoryLimit == start->MemoryLimit && now->MemoryUsed == start->MemoryUsed && now->ThreadLimit == start->ThreadLimit
                && now->ThreadsUsed == start->ThreadsUsed && now->CapabilityLimit == start->CapabilityLimit
                && now->CapabilitiesUsed == start->CapabilitiesUsed && now->CpuWeight == start->CpuWeight;
            if (!same)
            {
                Debug.Print("quota: not everything came back after");
                Debug.Print(after);
            }

            return same;
        }
    }
}
