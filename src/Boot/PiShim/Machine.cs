using System.Runtime;
using System.Runtime.CompilerServices;

namespace DotOS.Boot.PiShim
{
    /// <summary>What C# cannot say, in Entry.S.</summary>
    internal static unsafe class Machine
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_read32")]
        public static extern uint Read32(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_write32")]
        public static extern void Write32(ulong address, uint value);

        /// <summary>Waits until every access before it is done, devices' too.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_barrier")]
        public static extern void Barrier();

        /// <summary>Writes the caches back to memory there and empties them, for what looks past them: the VideoCore, and CPUs whose caches are off.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_clean")]
        public static extern void Clean(ulong start, ulong bytes);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_sync_code")]
        public static extern void SynchroniseCode(ulong start, ulong bytes);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_wake_others")]
        public static extern void WakeOthers();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_read_mpidr")]
        public static extern ulong ReadMpidr();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_read_counter")]
        public static extern ulong ReadCounter();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_read_counter_frequency")]
        public static extern ulong ReadCounterFrequency();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_secondary_address")]
        public static extern ulong SecondaryAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_next_cpu_address")]
        public static extern NextCpu* NextCpuAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_use_kernel_tables")]
        public static extern void UseKernelTables(ulong root);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_enter_kernel")]
        public static extern void EnterKernel(ulong entry, ulong stack);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("pi_hang")]
        public static extern void Hang();

        /// <summary>Waits this long, for a device that says nothing.</summary>
        public static void Wait(ulong microseconds)
        {
            var end = Deadline(microseconds);
            while (!IsPast(end))
            {
            }
        }

        public static ulong Deadline(ulong microseconds) => ReadCounter() + ReadCounterFrequency() * microseconds / 1_000_000 + 1;

        public static bool IsPast(ulong deadline) => ReadCounter() >= deadline;

        /// <summary>What pi_secondary in Entry.S reads: 24 bytes.</summary>
        internal struct NextCpu
        {
            /// <summary>The root of the kernel's half of the tables; the CPU sets it to 1 once it is there.</summary>
            public ulong RootThenStarted;
            public ulong Stack;
            public ulong Info;
        }
    }
}
