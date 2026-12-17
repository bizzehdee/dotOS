using System.Threading;
using DotKernel.Core.Boot;

namespace DotKernel.Core.Security
{
    /// <summary>
    /// The kernel's random numbers (#30, plan P1 "Kernel entropy"): SipHash-2-4 keyed with 128 bits drawn at boot from
    /// the same sources as the stack cookie (hardware RNG, device-tree seed, counter jitter; the seed is wiped right
    /// after), over a counter, fresh counter jitter and, where the CPU has one, a fresh hardware random value. SipHash is
    /// a pseudo-random function, so outputs are unpredictable without the key. Used for each process's stack cookie
    /// and, from #32, for ASLR.
    /// </summary>
    internal static class KernelRandom
    {
        private static ulong s_key0;
        private static ulong s_key1;
        private static long s_counter;

        public static bool Seeded { get; private set; }

        /// <summary>Called once, by StackCookie, with key material drawn from the boot entropy.</summary>
        public static void Seed(ulong key0, ulong key1)
        {
            s_key0 = key0;
            s_key1 = key1;
            Seeded = true;
        }

        public static ulong Next()
        {
            var hash = new SipHash24(s_key0, s_key1);
            hash.AppendUInt64((ulong)Interlocked.Add(ref s_counter, 1));
            hash.AppendUInt64(HalCpu.ReadCycleCounter());
            if (HalCpu.TryReadHardwareRandom(out var value, out _))
                hash.AppendUInt64(value);
            return hash.Finish();
        }
    }
}
