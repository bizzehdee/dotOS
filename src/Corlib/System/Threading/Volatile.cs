using System.Runtime.CompilerServices;

namespace System.Threading
{
    // Loads and stores the compiler and the CPU may not reorder, as in CoreLib. The JIT expands them, and
    // the bodies say the same through a volatile field. A write is a release on every architecture. A read
    // is an acquire on x64 and arm64 (`ldar`) but NOT on riscv64, where the JIT puts its fence before the
    // load: kernel code uses HalCpu.LoadAcquire instead (analyzer DK0006, docs/toolchain.md).
    public static class Volatile
    {
        [Intrinsic]
        public static int Read(ref int location) => Unsafe.As<int, VolatileInt32>(ref location).Value;

        [Intrinsic]
        public static uint Read(ref uint location) => Unsafe.As<uint, VolatileUInt32>(ref location).Value;

        [Intrinsic]
        public static long Read(ref long location) => Unsafe.As<long, VolatileIntPtr>(ref location).Value;

        [Intrinsic]
        public static ulong Read(ref ulong location) => Unsafe.As<ulong, VolatileUIntPtr>(ref location).Value;

        [Intrinsic]
        public static void Write(ref int location, int value) => Unsafe.As<int, VolatileInt32>(ref location).Value = value;

        [Intrinsic]
        public static void Write(ref uint location, uint value) => Unsafe.As<uint, VolatileUInt32>(ref location).Value = value;

        [Intrinsic]
        public static void Write(ref long location, long value) => Unsafe.As<long, VolatileIntPtr>(ref location).Value = (nint)value;

        [Intrinsic]
        public static void Write(ref ulong location, ulong value) => Unsafe.As<ulong, VolatileUIntPtr>(ref location).Value = (nuint)value;

        private struct VolatileInt32
        {
            public volatile int Value;
        }

        private struct VolatileUInt32
        {
            public volatile uint Value;
        }

        // C# allows no volatile long; every DotKernel architecture is 64-bit, so a native integer is one.
        private struct VolatileIntPtr
        {
            public volatile nint Value;
        }

        private struct VolatileUIntPtr
        {
            public volatile nuint Value;
        }
    }
}
