using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Sched;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// The numa scenario (#103), on a machine with two NUMA nodes or more: frames come from the node of the CPU that asks; address
    /// spaces are spread over the nodes and have their pages and tables at home; a thread wakes at home; what a full node has not
    /// comes from the nearest, in the order that is printed; and everything is given back.
    /// </summary>
    internal static unsafe class NumaScenarios
    {
        private const ulong Frames = 64;
        private const ulong Pages = 300;
        private const ulong UserAddress = 0x4000_0000;
        private const int Wakes = 100;
        private const long Pause = 1_000_000;

        private static int s_strays;

        public static void Run()
        {
            HalCpu.EnableInterrupts();
            if (HomeNodes.Count < 2)
                KernelStop.Fail("numa: one node only");

            EveryCpu();
            Spaces();
            Wake();
            ProcessReaper.WaitIdle();
            for (var i = 0; i < HomeNodes.Count; i++)
                Drain(i);
            KernelLog.WriteLine("numa: every node has given and got back all it had");
            KernelStop.Succeed();
        }

        private static void EveryCpu()
        {
            for (var cpu = 0; cpu < Cpus.Count; cpu++)
            {
                var thread = Scheduler.Create("numa-frames", &TakeFrames, cpu);
                Scheduler.SetAffinity(thread, 1UL << cpu);
                Scheduler.Start(thread);
                Scheduler.Join(thread);
            }

            if (s_strays != 0)
                KernelStop.Fail("numa: a CPU got frames of another node");
            KernelLog.WriteLine("numa: every CPU's frames are of its own node");
        }

        private static void TakeFrames(nint cpu)
        {
            var taken = stackalloc PhysAddr[(int)Frames];
            for (ulong i = 0; i < Frames; i++)
                taken[i] = PhysicalMemory.Allocate();
            for (ulong i = 0; i < Frames; i++)
            {
                if (HomeNodes.IdOf(PhysicalMemory.NodeOf(taken[i])) != Topology.Node((int)cpu))
                    s_strays++;
                PhysicalMemory.Free(taken[i]);
            }
        }

        [KernelAllocates]
        private static void Spaces()
        {
            var count = 2 * HomeNodes.Count;
            var spaces = new AddressSpace[count];
            var homes = stackalloc int[MemoryNodes.MaxNodes];
            for (var i = 0; i < MemoryNodes.MaxNodes; i++)
                homes[i] = 0;
            for (var i = 0; i < count; i++)
            {
                // Its pages, the root and the tables below it: all from its home.
                spaces[i] = AddressSpace.TryCreate((uint)(1 + i));
                var home = spaces[i].HomeNode;
                homes[home]++;
                var before = FreeOn(home);
                if (spaces[i].MapZeroed(new VirtAddr(UserAddress), Pages, PageFlags.Read | PageFlags.Write) != MapResult.Mapped)
                    KernelStop.Fail("numa: could not map");
                if (before - FreeOn(home) <= Pages || PhysicalMemory.NodeOf(spaces[i].Root) != home)
                    KernelStop.Fail("numa: the page tables are not at home");
                for (ulong page = 0; page < Pages; page++)
                {
                    if (!spaces[i].Translate(new VirtAddr(UserAddress + page * PhysAddr.FrameSize), out var frame, out _) || PhysicalMemory.NodeOf(frame) != home)
                        KernelStop.Fail("numa: a page is not at home");
                }
            }

            for (var i = 0; i < HomeNodes.Count; i++)
            {
                if (homes[i] != 2)
                    KernelStop.Fail("numa: the address spaces are not spread evenly");
            }

            for (var i = 0; i < count; i++)
            {
                spaces[i].Destroy();
                spaces[i].Release();
            }

            Kernel.Free(spaces);
            KernelLog.WriteLine("numa: address spaces are spread evenly, with pages and tables at home");
        }

        // With nothing else to do, a thread that sleeps wakes at home, wherever it slept.
        [KernelAllocates]
        private static void Wake()
        {
            for (var node = 0; node < HomeNodes.Count; node++)
            {
                var group = Scheduler.CreateGroup("numa", Weights.NiceZero);
                group.HomeNode = HomeNodes.IdOf(node);
                var thread = Scheduler.Create("numa-wake", &SleepAndLook, group.HomeNode, group);
                Scheduler.Start(thread);
                Scheduler.Join(thread);
            }

            // This thread keeps a CPU of its own node busy until it waits, so the first of each may be elsewhere.
            if (s_strays > HomeNodes.Count)
                KernelStop.Fail("numa: a thread woke away from home");
            KernelLog.WriteLine("numa: threads wake at home");
        }

        private static void SleepAndLook(nint home)
        {
            for (var i = 0; i < Wakes; i++)
            {
                Scheduler.Sleep(Pause);
                if (Topology.Node(Cpus.CurrentIndex) != (int)home)
                    s_strays++;
            }
        }

        // Takes every frame, starting at `node`, chained through their own first word as FrameStress does.
        private static void Drain(int node)
        {
            var before = stackalloc ulong[MemoryNodes.MaxNodes];
            for (var i = 0; i < HomeNodes.Count; i++)
                before[i] = FreeOn(i);

            KernelLog.Write("numa: from node ");
            KernelLog.WriteDecimal((ulong)HomeNodes.IdOf(node));
            KernelLog.Write(" memory comes from");
            var last = MemoryNodes.None;
            ulong chain = 0;
            while (PhysicalMemory.TryAllocate(node, out var frame))
            {
                *PhysicalMemory.Map(frame) = chain;
                chain = frame.Value;
                var from = PhysicalMemory.NodeOf(frame);
                if (from != last && from != MemoryNodes.None)
                {
                    KernelLog.Write(" ");
                    KernelLog.WriteDecimal((ulong)HomeNodes.IdOf(from));
                    last = from;
                }
            }

            KernelLog.WriteLine();
            for (var i = 0; i < HomeNodes.Count; i++)
            {
                if (FreeOn(i) != 0)
                    KernelStop.Fail("numa: a node counts free frames when there are none");
            }

            while (chain != 0)
            {
                var frame = new PhysAddr(chain);
                chain = *PhysicalMemory.Map(frame);
                PhysicalMemory.Free(frame);
            }

            for (var i = 0; i < HomeNodes.Count; i++)
            {
                if (FreeOn(i) != before[i])
                    KernelStop.Fail("numa: a node did not get back what it gave");
            }
        }

        private static ulong FreeOn(int node)
        {
            PhysicalMemory.CountOn(node, out var free, out _);
            return free;
        }
    }
}
