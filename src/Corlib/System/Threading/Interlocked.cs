using System.Runtime.CompilerServices;

namespace System.Threading
{
    // Atomic read-modify-write operations. The JIT recognises these by namespace, type and name and expands
    // them inline (x64 `lock cmpxchg`/`xchg`/`lock xadd`; arm64 `ldaxr`/`stlxr` loops followed by `dmb ish`;
    // riscv64 `lr`/`sc` loops and `amo*.aqrl`). Each is a full barrier. The bodies call themselves, as
    // CoreLib's do: they are never compiled, because the expansion is mandatory.
    public static class Interlocked
    {
        [Intrinsic]
        public static int CompareExchange(ref int location1, int value, int comparand) =>
            CompareExchange(ref location1, value, comparand);

        [Intrinsic]
        public static long CompareExchange(ref long location1, long value, long comparand) =>
            CompareExchange(ref location1, value, comparand);

        [Intrinsic]
        public static int Exchange(ref int location1, int value) => Exchange(ref location1, value);

        [Intrinsic]
        public static long Exchange(ref long location1, long value) => Exchange(ref location1, value);

        /// <summary>Adds <paramref name="value"/> and returns the sum, as CoreLib's does (an `xadd` or `amoadd`).</summary>
        public static int Add(ref int location1, int value) => ExchangeAdd(ref location1, value) + value;

        /// <summary>Adds <paramref name="value"/> and returns the sum, as CoreLib's does (an `xadd` or `amoadd`).</summary>
        public static long Add(ref long location1, long value) => ExchangeAdd(ref location1, value) + value;

        // Internal in CoreLib too, so kernel code written against Add also compiles in the host tests.
        [Intrinsic]
        internal static int ExchangeAdd(ref int location1, int value) => ExchangeAdd(ref location1, value);

        [Intrinsic]
        internal static long ExchangeAdd(ref long location1, long value) => ExchangeAdd(ref location1, value);

        [Intrinsic]
        public static void MemoryBarrier() => MemoryBarrier();
    }
}
