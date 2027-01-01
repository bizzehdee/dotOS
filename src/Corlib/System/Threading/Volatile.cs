using System.Runtime.CompilerServices;

namespace System.Threading
{
    // Loads and stores the compiler and the CPU may not reorder, as in CoreLib. The JIT expands them, and
    // the bodies say the same through a volatile field. A write is a release on every architecture. A read
    // is an acquire on x64 and arm64 (`ldar`) but NOT on riscv64, where the JIT puts its fence before the
    // load: kernel code uses HalCpu.LoadAcquire instead (analyzer DK0006, wiki page Threads-and-processors).
    public static class Volatile
    {
        [Intrinsic]
        public static byte Read(ref byte location) => Unsafe.As<byte, VolatileByte>(ref location).Value;

        [Intrinsic]
        public static ushort Read(ref ushort location) => Unsafe.As<ushort, VolatileUInt16>(ref location).Value;

        [Intrinsic]
        public static void Write(ref byte location, byte value) => Unsafe.As<byte, VolatileByte>(ref location).Value = value;

        [Intrinsic]
        public static void Write(ref ushort location, ushort value) => Unsafe.As<ushort, VolatileUInt16>(ref location).Value = value;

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

        public static bool Read(ref bool location) => Unsafe.As<bool, VolatileByte>(ref location).Value != 0;

        public static void Write(ref bool location, bool value) => Unsafe.As<bool, VolatileByte>(ref location).Value = value ? (byte)1 : (byte)0;

        public static T Read<T>(ref T location)
            where T : class => Unsafe.As<T>(Unsafe.As<T, VolatileObject>(ref location).Value);

        public static void Write<T>(ref T location, T value)
            where T : class => Unsafe.As<T, VolatileObject>(ref location).Value = value;

        private struct VolatileObject
        {
            public volatile object Value;
        }

        private struct VolatileByte
        {
            public volatile byte Value;
        }

        private struct VolatileUInt16
        {
            public volatile ushort Value;
        }

        private struct VolatileInt32
        {
            public volatile int Value;
        }

        private struct VolatileUInt32
        {
            public volatile uint Value;
        }

        // C# allows no volatile long; every dotOS architecture is 64-bit, so a native integer is one.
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
