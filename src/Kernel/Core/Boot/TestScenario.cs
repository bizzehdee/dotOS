using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Hal;

namespace DotKernel.Core.Boot
{
    // What the integration tests ask for with `dk.test-scenario=<name>` on the command line (build/build.sh
    // makes one disk image per scenario): deliberate faults, each of which must panic, so one that returns
    // is a failure; and stress runs, which end boot themselves with success or failure.
    internal static unsafe class TestScenario
    {
        // In the lower half, which Limine leaves unmapped (on arm64 only the PL011 page is mapped there).
        private const ulong UnmappedAddress = 0x8;

        public static void RunIfRequested(ImageLayout* layout)
        {
            if (CommandLine.HasToken("dk.test-scenario=page-fault"))
            {
                KernelLog.WriteLine("test scenario: page-fault");
                var value = *(ulong*)UnmappedAddress;
                KernelLog.WriteHex(value, 16);
            }
            else if (CommandLine.HasToken("dk.test-scenario=write-code"))
            {
                KernelLog.WriteLine("test scenario: write-code");
                delegate* unmanaged<void> code = &CodeTarget;
                *(byte*)code = 0;
            }
            else if (CommandLine.HasToken("dk.test-scenario=write-code-alias"))
            {
                // The kernel's code through its direct-map alias (#112): readable, never writable.
                KernelLog.WriteLine("test scenario: write-code-alias");
                delegate* unmanaged<void> code = &CodeTarget;
                if (!HalMmu.Translate(KernelAddressSpace.Root, new VirtAddr((ulong)code), out var physical, out _, out _))
                    KernelStop.Fail("the kernel's code is not mapped");
                var alias = (byte*)(PhysicalMemory.DirectMapOffset + physical.Value);
                KernelLog.Write("code alias: ");
                KernelLog.WriteHex((ulong)alias, 16);
                KernelLog.Write(" reads ");
                KernelLog.WriteHex(*alias, 2);
                KernelLog.WriteLine();
                *alias = 0;
            }
            else if (CommandLine.HasToken("dk.test-scenario=execute-data"))
            {
                KernelLog.WriteLine("test scenario: execute-data");
                // A managed function pointer: an unmanaged one would need ILC's GC-transition helpers.
                // The address is page-aligned, so NativeAOT's fat-pointer bit (1) is clear.
                var data = (delegate*<void>)layout->BootStackBase;
                data();
            }
            else if (CommandLine.HasToken("dk.test-scenario=invalid-instruction"))
            {
                KernelLog.WriteLine("test scenario: invalid-instruction");
                HalCpu.RaiseInvalidInstruction();
            }
            else if (CommandLine.HasToken("dk.test-scenario=frame-stress"))
            {
                KernelLog.WriteLine("test scenario: frame-stress");
                FrameStress.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=map-stress"))
            {
                KernelLog.WriteLine("test scenario: map-stress");
                MapStress.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=cache-modes"))
            {
                KernelLog.WriteLine("test scenario: cache-modes");
                CacheModes.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=heap-stress"))
            {
                KernelLog.WriteLine("test scenario: heap-stress");
                HalCpu.EnableInterrupts();      // freeing a large object waits for the other CPUs (#158)
                HeapScenarios.Stress();
            }
            else if (CommandLine.HasToken("dk.test-scenario=heap-overrun"))
            {
                KernelLog.WriteLine("test scenario: heap-overrun");
                HeapScenarios.Overrun();
            }
            else if (CommandLine.HasToken("dk.test-scenario=heap-double-free"))
            {
                KernelLog.WriteLine("test scenario: heap-double-free");
                HeapScenarios.DoubleFree();
            }
            else if (CommandLine.HasToken("dk.test-scenario=ownership"))
            {
                KernelLog.WriteLine("test scenario: ownership");
                OwnershipScenarios.Ownership(layout);
            }
            else if (CommandLine.HasToken("dk.test-scenario=free-reserved"))
            {
                KernelLog.WriteLine("test scenario: free-reserved");
                OwnershipScenarios.FreeReserved(layout);
            }
            else if (CommandLine.HasToken("dk.test-scenario=runtime"))
            {
                KernelLog.WriteLine("test scenario: runtime");
                RuntimeScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=bad-cast"))
            {
                KernelLog.WriteLine("test scenario: bad-cast");
                RuntimeScenarios.BadCast();
            }
            else if (CommandLine.HasToken("dk.test-scenario=array-store"))
            {
                KernelLog.WriteLine("test scenario: array-store");
                RuntimeScenarios.ArrayStore();
            }
            else if (CommandLine.HasToken("dk.test-scenario=throw"))
            {
                KernelLog.WriteLine("test scenario: throw");
                RuntimeScenarios.Throw();
            }
            else if (CommandLine.HasToken("dk.test-scenario=stack-overrun"))
            {
                KernelLog.WriteLine("test scenario: stack-overrun");
                RuntimeScenarios.StackOverrun();
            }
            else if (CommandLine.HasToken("dk.test-scenario=write-cookie"))
            {
                KernelLog.WriteLine("test scenario: write-cookie");
                *(ulong*)layout->SecurityCookie = 0;
            }
            else if (CommandLine.HasToken("dk.test-scenario=fp-trap"))
            {
                KernelLog.WriteLine("test scenario: fp-trap");
                TrapScenarios.FpTrap();
            }
            else if (CommandLine.HasToken("dk.test-scenario=tick"))
            {
                KernelLog.WriteLine("test scenario: tick");
                InterruptScenarios.PeriodicTick();
            }
            else if (CommandLine.HasToken("dk.test-scenario=serial-receive"))
            {
                KernelLog.WriteLine("test scenario: serial-receive");
                InterruptScenarios.SerialReceive();
            }
            else if (CommandLine.HasToken("dk.test-scenario=spinlock"))
            {
                KernelLog.WriteLine("test scenario: spinlock");
                LockScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=spinlock-unmasked"))
            {
                KernelLog.WriteLine("test scenario: spinlock-unmasked");
                LockScenarios.Unmasked();
            }
            else if (CommandLine.HasToken("dk.test-scenario=threads"))
            {
                KernelLog.WriteLine("test scenario: threads");
                ThreadScenarios.Threads();
            }
            else if (CommandLine.HasToken("dk.test-scenario=preempt"))
            {
                KernelLog.WriteLine("test scenario: preempt");
                ThreadScenarios.Preempt();
            }
            else if (CommandLine.HasToken("dk.test-scenario=stack-overflow"))
            {
                KernelLog.WriteLine("test scenario: stack-overflow");
                ThreadScenarios.StackOverflow();
            }
            else if (CommandLine.HasToken("dk.test-scenario=smp-panic"))
            {
                KernelLog.WriteLine("test scenario: smp-panic");
                SmpScenarios.PanicElsewhere();
            }
            else if (CommandLine.HasToken("dk.test-scenario=cpu-hot-plug"))
            {
                KernelLog.WriteLine("test scenario: cpu-hot-plug");
                CpuHotPlugScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=idle-states"))
            {
                KernelLog.WriteLine("test scenario: idle-states");
                IdleStateScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sleep"))
            {
                KernelLog.WriteLine("test scenario: sleep");
                SleepScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=smp"))
            {
                KernelLog.WriteLine("test scenario: smp");
                SmpScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=topology"))
            {
                KernelLog.WriteLine("test scenario: topology");
                Topology.WritePerCpu();
                KernelStop.Succeed();
            }
            else if (CommandLine.HasToken("dk.test-scenario=numa"))
            {
                KernelLog.WriteLine("test scenario: numa");
                NumaScenarios.Run();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-busy"))
            {
                KernelLog.WriteLine("test scenario: sched-busy");
                SchedScenarios.Busy();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-groups"))
            {
                KernelLog.WriteLine("test scenario: sched-groups");
                SchedScenarios.Groups();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-latency"))
            {
                KernelLog.WriteLine("test scenario: sched-latency");
                SchedScenarios.Latency();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-rt"))
            {
                KernelLog.WriteLine("test scenario: sched-rt");
                SchedScenarios.RealTime();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-affinity"))
            {
                KernelLog.WriteLine("test scenario: sched-affinity");
                SchedScenarios.Affinity();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-turns"))
            {
                KernelLog.WriteLine("test scenario: sched-turns");
                SchedScenarios.Turns();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-sleepers"))
            {
                KernelLog.WriteLine("test scenario: sched-sleepers");
                SchedScenarios.Sleepers();
            }
            else if (CommandLine.HasToken("dk.test-scenario=sched-tickless"))
            {
                KernelLog.WriteLine("test scenario: sched-tickless");
                SchedScenarios.Tickless();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-threads"))
            {
                KernelLog.WriteLine("test scenario: user-threads");
                UserScenarios.Threads();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-faults"))
            {
                KernelLog.WriteLine("test scenario: user-faults");
                UserScenarios.Faults();
            }
            else if (CommandLine.HasToken("dk.test-scenario=signed-returns"))
            {
                KernelLog.WriteLine("test scenario: signed-returns");
                UserScenarios.SignedReturns();
            }
            else if (CommandLine.HasToken("dk.test-scenario=program-tables"))
            {
                KernelLog.WriteLine("test scenario: program-tables");
                UserScenarios.ProgramTables(layout);
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-syscalls"))
            {
                KernelLog.WriteLine("test scenario: user-syscalls");
                UserScenarios.Syscalls();
            }
            else if (CommandLine.HasToken("dk.test-scenario=syscall-fuzz-random"))
            {
                KernelLog.WriteLine("test scenario: syscall-fuzz-random");
                FuzzScenarios.Random();
            }
            else if (CommandLine.HasToken("dk.test-scenario=syscall-fuzz"))
            {
                KernelLog.WriteLine("test scenario: syscall-fuzz");
                FuzzScenarios.Fixed();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-revoke"))
            {
                KernelLog.WriteLine("test scenario: user-revoke");
                KernelTestScenarios.Run("revoke");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-ipc"))
            {
                KernelLog.WriteLine("test scenario: user-ipc");
                IpcScenarios.Messages();
            }
            else if (CommandLine.HasToken("dk.test-scenario=ipc-pingpong"))
            {
                KernelLog.WriteLine("test scenario: ipc-pingpong");
                IpcScenarios.PingPong();
            }
            else if (CommandLine.HasToken("dk.test-scenario=ipc-pingpong-deferred"))
            {
                KernelLog.WriteLine("test scenario: ipc-pingpong-deferred");
                IpcScenarios.PingPong(deferred: true);
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-lend"))
            {
                KernelLog.WriteLine("test scenario: user-lend");
                IpcScenarios.Lending();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-lend-exit"))
            {
                KernelLog.WriteLine("test scenario: user-lend-exit");
                IpcScenarios.LendingExit();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-peer-died"))
            {
                KernelLog.WriteLine("test scenario: user-peer-died");
                IpcScenarios.PeerDied();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-kill"))
            {
                KernelLog.WriteLine("test scenario: user-kill");
                IpcScenarios.Kill();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-kill-storm"))
            {
                KernelLog.WriteLine("test scenario: user-kill-storm");
                IpcScenarios.KillStorm();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-kill-lend"))
            {
                KernelLog.WriteLine("test scenario: user-kill-lend");
                IpcScenarios.KillLend();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-kill-chain"))
            {
                KernelLog.WriteLine("test scenario: user-kill-chain");
                IpcScenarios.KillChain();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-notify"))
            {
                KernelLog.WriteLine("test scenario: user-notify");
                IpcScenarios.Notifications();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-irq"))
            {
                KernelLog.WriteLine("test scenario: user-irq");
                IpcScenarios.Interrupts();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-memory"))
            {
                KernelLog.WriteLine("test scenario: user-memory");
                IpcScenarios.Memory();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-thread-create"))
            {
                KernelLog.WriteLine("test scenario: user-thread-create");
                KernelTestScenarios.Run("threads");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-quota"))
            {
                KernelLog.WriteLine("test scenario: user-quota");
                KernelTestScenarios.Quota();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-spawn"))
            {
                KernelLog.WriteLine("test scenario: user-spawn");
                KernelTestScenarios.Spawn();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-exception"))
            {
                KernelLog.WriteLine("test scenario: user-exception");
                KernelTestScenarios.Run("exception");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-suspend"))
            {
                KernelLog.WriteLine("test scenario: user-suspend");
                KernelTestScenarios.Run("suspend");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-futex"))
            {
                KernelLog.WriteLine("test scenario: user-futex");
                KernelTestScenarios.Run("futex");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-runtime"))
            {
                KernelLog.WriteLine("test scenario: user-runtime");
                KernelTestScenarios.Runtime();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-suspend-stress"))
            {
                KernelLog.WriteLine("test scenario: user-suspend-stress");
                KernelTestScenarios.GcStress(10, "suspend-stress");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-kill-suspended"))
            {
                KernelLog.WriteLine("test scenario: user-kill-suspended");
                KernelTestScenarios.KillSuspended();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-app"))
            {
                KernelLog.WriteLine("test scenario: user-app");
                KernelTestScenarios.App();
            }
            else if (CommandLine.HasToken("dk.test-scenario=dma"))
            {
                KernelLog.WriteLine("test scenario: dma");
                HardwareScenarios.Dma();
            }
            else if (CommandLine.HasToken("dk.test-scenario=hardware"))
            {
                KernelLog.WriteLine("test scenario: hardware");
                HardwareScenarios.Hardware();
            }
            else if (CommandLine.HasToken("dk.test-scenario=driver-sdk"))
            {
                KernelLog.WriteLine("test scenario: driver-sdk");
                HardwareScenarios.DriverSdk();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-ioports"))
            {
                KernelLog.WriteLine("test scenario: user-ioports");
                HardwareScenarios.IoPorts();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-ipc-generated"))
            {
                KernelLog.WriteLine("test scenario: user-ipc-generated");
                IpcScenarios.Generated();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-bcl"))
            {
                KernelLog.WriteLine("test scenario: user-bcl");
                KernelTestScenarios.Bcl();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-exceptions"))
            {
                KernelLog.WriteLine("test scenario: user-exceptions");
                KernelTestScenarios.Exceptions();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-tasks"))
            {
                KernelLog.WriteLine("test scenario: user-tasks");
                KernelTestScenarios.Tasks();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-tasks-speed"))
            {
                KernelLog.WriteLine("test scenario: user-tasks-speed");
                KernelTestScenarios.Run("tasks-speed");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-gc"))
            {
                KernelLog.WriteLine("test scenario: user-gc");
                KernelTestScenarios.Gc();
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-gc-speed"))
            {
                KernelLog.WriteLine("test scenario: user-gc-speed");
                KernelTestScenarios.Run("gc-speed");
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-gc-stress"))
            {
                KernelLog.WriteLine("test scenario: user-gc-stress");
                KernelTestScenarios.GcStress(30);
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-gc-stress-long"))
            {
                KernelLog.WriteLine("test scenario: user-gc-stress-long");
                KernelTestScenarios.GcStress(600);
            }
            else if (CommandLine.HasToken("dk.test-scenario=user-caps"))
            {
                KernelLog.WriteLine("test scenario: user-caps");
                KernelTestScenarios.Run("caps");
            }
            else if (CommandLine.HasToken("dk.test-scenario=fail-fast"))
            {
                KernelLog.WriteLine("test scenario: fail-fast");
                var text = "x";
                KernelLog.WriteHex(text[text.Length], 2);
            }
            else
            {
                return;
            }

            KernelStop.Fail("test scenario did not panic");
        }

        // Only its address is used: the write-code scenario writes to its first byte.
        [UnmanagedCallersOnly]
        private static void CodeTarget()
        {
        }
    }
}
