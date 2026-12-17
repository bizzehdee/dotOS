using System.Runtime.CompilerServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The kernel heap's test scenarios (M2 #15). heap-stress allocates objects of several classes, arrays
    // in every size class and large arrays, checks every one, frees them all in a mixed order and checks
    // that nothing leaked. heap-overrun writes to a large object's guard page, which must fault.
    // heap-double-free frees an object twice, which must panic. Written before the write barriers (M3),
    // the objects hold value types only and are kept by address in nint arrays, so these scenarios test the
    // heap without the runtime helpers.
    internal static unsafe class HeapScenarios
    {
        private const int ObjectCount = 10_000;
        private const int LargeCount = 64;
        private const long Pattern = 0x0D07_0B1E_C700_0000;

        [KernelAllocates]
        public static void Stress()
        {
            var before = PhysicalMemory.FreeFrames;
            var directoryBefore = KernelHeap.DirectoryFrames;
            // Objects that live for the whole boot (the boot thread's, #23) keep their pages.
            var slabPagesBefore = KernelHeap.SlabPages;
            var largePagesBefore = KernelHeap.LargePages;

            var objects = new nint[ObjectCount];
            for (var i = 0; i < ObjectCount; i++)
            {
                switch (i % 3)
                {
                    case 0:
                        objects[i] = Address(new Small { Value = Pattern + i });
                        break;
                    case 1:
                        objects[i] = Address(new Medium
                        {
                            First = Pattern + i, Second = i, Third = i, Fourth = i, Fifth = i,
                            Sixth = i, Seventh = i, Eighth = i, Last = ~(Pattern + i),
                        });
                        break;
                    default:
                        var large = new Wide { Tag = Pattern + i };
                        large.Data.Bytes[599] = (byte)i;
                        objects[i] = Address(large);
                        break;
                }
            }

            // byte, int and long arrays whose blocks fall in every size class from 16 to 2048 bytes.
            var arrays = new nint[3 * 9];
            var lengths = new nint[3 * 9];
            for (var size = 0; size < 9; size++)
            {
                var bytes = (1 << (size + 3)) - 24;
                if (bytes < 1)
                    bytes = 1;
                lengths[size] = bytes;
                lengths[9 + size] = bytes / 4 + 1;
                lengths[18 + size] = bytes / 8 + 1;
                var b = new byte[lengths[size]];
                var n = new int[lengths[9 + size]];
                var l = new long[lengths[18 + size]];
                for (var k = 0; k < b.Length; k++)
                    b[k] = (byte)(k + size);
                for (var k = 0; k < n.Length; k++)
                    n[k] = k * 3 + size;
                for (var k = 0; k < l.Length; k++)
                    l[k] = Pattern + k + size;
                arrays[size] = Address(b);
                arrays[9 + size] = Address(n);
                arrays[18 + size] = Address(l);
            }

            var larges = new nint[LargeCount];
            for (var i = 0; i < LargeCount; i++)
            {
                var data = new byte[(5 + i) * 1024];
                data[0] = (byte)i;
                data[data.Length - 1] = (byte)~i;
                larges[i] = Address(data);
            }

            for (var i = 0; i < ObjectCount; i++)
            {
                var correct = (i % 3) switch
                {
                    0 => As<Small>(objects[i]).Value == Pattern + i,
                    1 => As<Medium>(objects[i]).First == Pattern + i && As<Medium>(objects[i]).Fifth == i
                        && As<Medium>(objects[i]).Last == ~(Pattern + i),
                    _ => As<Wide>(objects[i]).Tag == Pattern + i && As<Wide>(objects[i]).Data.Bytes[599] == (byte)i,
                };
                if (!correct)
                    Fail("an object does not hold what was written to it");
            }

            for (var size = 0; size < 9; size++)
            {
                var b = As<byte[]>(arrays[size]);
                var n = As<int[]>(arrays[9 + size]);
                var l = As<long[]>(arrays[18 + size]);
                if (b.Length != lengths[size] || n.Length != lengths[9 + size] || l.Length != lengths[18 + size])
                    Fail("an array has the wrong length");
                for (var k = 0; k < b.Length; k++)
                {
                    if (b[k] != (byte)(k + size))
                        Fail("a byte array does not hold what was written to it");
                }

                for (var k = 0; k < n.Length; k++)
                {
                    if (n[k] != k * 3 + size)
                        Fail("an int array does not hold what was written to it");
                }

                for (var k = 0; k < l.Length; k++)
                {
                    if (l[k] != Pattern + k + size)
                        Fail("a long array does not hold what was written to it");
                }
            }

            for (var i = 0; i < LargeCount; i++)
            {
                var data = As<byte[]>(larges[i]);
                if (data.Length != (5 + i) * 1024 || data[0] != (byte)i || data[data.Length - 1] != (byte)~i)
                    Fail("a large array does not hold what was written to it");
            }

            // Even objects first, then odd, so slabs empty out of order; arrays from the end; large ones
            // alternately from both ends.
            for (var i = 0; i < ObjectCount; i += 2)
                Kernel.Free(As<object>(objects[i]));
            for (var i = 1; i < ObjectCount; i += 2)
                Kernel.Free(As<object>(objects[i]));
            for (var i = arrays.Length - 1; i >= 0; i--)
                Kernel.Free(As<object>(arrays[i]));
            for (var i = 0; i < LargeCount / 2; i++)
            {
                Kernel.Free(As<object>(larges[i]));
                Kernel.Free(As<object>(larges[LargeCount - 1 - i]));
            }

            Kernel.Free(objects);
            Kernel.Free(arrays);
            Kernel.Free(lengths);
            Kernel.Free(larges);

            if (KernelHeap.SlabPages != slabPagesBefore || KernelHeap.LargePages != largePagesBefore)
                Fail("the heap still holds pages after every object was freed");
            if (PhysicalMemory.FreeFrames != before - (KernelHeap.DirectoryFrames - directoryBefore))
                Fail("frames leaked");

            KernelLog.Write("heap stress: ");
            KernelLog.WriteDecimal(ObjectCount + 3 * 9 + LargeCount + 4);
            KernelLog.WriteLine(" objects allocated and freed");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        public static void Overrun()
        {
            var data = new byte[5000];
            if (!KernelHeap.TryGetGuardPage((ulong)Address(data) - 8, out var guard))
                Fail("the array is not a large object");
            KernelLog.Write("heap overrun: writing to the guard page at ");
            KernelLog.WriteHex(guard, 16);
            KernelLog.WriteLine();
            *(byte*)guard = 1;
            Fail("the guard page did not fault");
        }

        // A second object keeps the slab alive, so the heap sees the slot freed twice rather than a slab
        // that is gone.
        [KernelAllocates]
        public static void DoubleFree()
        {
            var keep = new Small { Value = Pattern };
            var once = new Small { Value = Pattern + 1 };
            Kernel.Free(once);
            Kernel.Free(once);
            Kernel.Free(keep);
            Fail("freeing twice did not panic");
        }

        private static nint Address(object value) => Unsafe.As<object, nint>(ref value);

        private static T As<T>(nint address)
            where T : class => Unsafe.As<nint, T>(ref address);

        private static void Fail(string what)
        {
            KernelLog.Write("boot stopped: heap: ");
            KernelLog.WriteLine(what);
            KernelStop.Stop(EmulatorExit.Failure);
        }

        private sealed class Small
        {
            public long Value;
        }

        private sealed class Medium
        {
            public long First;
            public long Second;
            public long Third;
            public long Fourth;
            public long Fifth;
            public long Sixth;
            public long Seventh;
            public long Eighth;
            public long Last;
        }

        private sealed class Wide
        {
            public Block600 Data;
            public long Tag;
        }

        private struct Block600
        {
            public fixed byte Bytes[600];
        }
    }
}
