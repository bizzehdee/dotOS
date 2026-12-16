using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotKernel.RuntimeHelperProbe
{
    // One export per feature, so each demanded symbol can be attributed to the feature that needs it.
    // Arguments come from the caller so ILC cannot fold the code away.
    internal static unsafe class Features
    {
        public static int Seed;

        // Factories the JIT cannot inline, so callers cannot see the concrete type and devirtualise.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Shape MakeShape(int kind) => kind == 0 ? new Square(kind) : new Rectangle(kind, 2);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IMeasure MakeMeasure(int kind) => kind switch
        {
            0 => new Ruler(),
            1 => new Tape(kind),
            2 => new Chain(kind),
            3 => new Laser(kind),
            _ => new Pace(kind),
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Box(int value) => value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Unbox(object boxed) => (int)boxed;

        [UnmanagedCallersOnly(EntryPoint = "probe_allocate_object")]
        private static int AllocateObject(int kind) => MakeShape(kind).Area();

        [UnmanagedCallersOnly(EntryPoint = "probe_allocate_array")]
        private static int AllocateArray(int length) => new int[length].Length;

        [UnmanagedCallersOnly(EntryPoint = "probe_allocate_string")]
        private static int AllocateString(int length) => new string('x', length).Length;

        [UnmanagedCallersOnly(EntryPoint = "probe_virtual_call")]
        private static int VirtualCall(int kind) => MakeShape(kind).Area();

        [UnmanagedCallersOnly(EntryPoint = "probe_interface_call")]
        private static int InterfaceCall(int kind)
        {
            IShape shape = MakeShape(kind);
            return shape.Area();
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_interface_dispatch")]
        private static int InterfaceDispatch(int kind)
        {
            return MakeMeasure(kind).Length();
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_generic_virtual_call")]
        private static int GenericVirtualCall(int kind) => MakeShape(kind).Echo(kind);

        [UnmanagedCallersOnly(EntryPoint = "probe_casts")]
        private static int Casts(int kind)
        {
            object shape = MakeShape(kind);
            int result = 0;
            if (shape is Square)
                result += 1;
            if (shape as IShape != null)
                result += 2;
            result += ((Shape)shape).Area();
            result += ((IShape)shape).Area();
            return result;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_array_covariant_store")]
        private static int ArrayCovariantStore(int kind)
        {
            Shape[] shapes = kind == 0 ? new Square[1] : new Shape[1];
            shapes[0] = MakeShape(kind);
            return shapes.Length;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_box_unbox")]
        private static int BoxUnbox(int value) => Unbox(Box(value));

        [UnmanagedCallersOnly(EntryPoint = "probe_large_struct")]
        private static long LargeStructCopy(LargeStruct* source, LargeStruct* destination)
        {
            LargeStruct copy = *source;
            *destination = copy;
            *source = default;
            return copy.A15;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_static_constructor")]
        private static int StaticConstructor() => StaticWithConstructor.Value;

        [UnmanagedCallersOnly(EntryPoint = "probe_generic_static")]
        private static int GenericStatic(int value)
        {
            GenericHolder<int>.Value = value;
            GenericHolder<Shape>.Value = MakeShape(value);
            return GenericHolder<int>.Value;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_thread_static")]
        private static int ThreadStatic(int value)
        {
            ThreadLocalHolder.Value += value;
            return ThreadLocalHolder.Value;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_stackalloc")]
        private static int StackAlloc(int length)
        {
            byte* buffer = stackalloc byte[length];
            buffer[0] = 1;
            Span<byte> large = stackalloc byte[16384];
            large[length] = 2;
            return buffer[0] + large[length];
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_int64_arithmetic")]
        private static long Int64Arithmetic(long a, long b, ulong c, ulong d) => a * b + a / b + a % b + (long)(c / d) + (long)(c % d);

        [UnmanagedCallersOnly(EntryPoint = "probe_float_conversions")]
        private static long FloatConversions(double d, float f, long l, ulong u)
            => (long)d + (long)(ulong)d + (long)f + (long)(ulong)f + (long)(double)l + (long)(double)u + (long)(float)l + (long)(float)u + (int)d + (int)(uint)d;

        [UnmanagedCallersOnly(EntryPoint = "probe_float_remainder")]
        private static double FloatRemainder(double a, double b, float c, float e) => a % b + c % e;

        [UnmanagedCallersOnly(EntryPoint = "probe_checked_arithmetic")]
        private static long CheckedArithmetic(int a, int b, long c, long e, double d)
            => checked(a + b) + checked(c * e) + checked((long)d) + checked((int)c);

        [UnmanagedCallersOnly(EntryPoint = "probe_exceptions")]
        private static int Exceptions(int value)
        {
            try
            {
                if (value < 0)
                    throw new ProbeException();
                return value;
            }
            catch (ProbeException)
            {
                return -1;
            }
            finally
            {
                Seed++;
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_delegate")]
        private static int DelegateInvocation(int value)
        {
            Transform transform = Double;
            return transform(value);
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_delegate_closed_instance")]
        private static int ClosedInstanceDelegateInvocation(int value)
        {
            Transform transform = new Scale(value).Apply;
            return transform(value);
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_reference_field_store")]
        private static int ReferenceFieldStore(int kind)
        {
            var holder = new Holder();
            holder.Shape = MakeShape(kind);
            return holder.Shape.Area();
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_reference_byref_store")]
        private static int ReferenceByRefStore(int kind)
        {
            var holder = new Holder();
            Assign(ref holder.Shape, MakeShape(kind));
            return holder.Shape.Area();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Assign(ref Shape location, Shape value) => location = value;

        [UnmanagedCallersOnly(EntryPoint = "probe_struct_with_references_copy")]
        private static int StructWithReferencesCopy(int kind)
        {
            var holder = new PairHolder();
            var pair = new ShapePair { First = MakeShape(kind), Second = MakeShape(kind + 1), Tag = kind };
            holder.Pair = pair;
            return holder.Pair.First.Area() + holder.Pair.Tag;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_span_of_struct")]
        private static int SpanOfStruct(int length)
        {
            Span<Point> points = stackalloc Point[8];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Point { X = i, Y = length };
            Span<Point> tail = points.Slice(2, 4);
            return tail[1].X + tail[3].Y + tail.Length;
        }

        [UnmanagedCallersOnly(EntryPoint = "probe_generic_over_struct")]
        private static int GenericOverStruct(int value)
        {
            var box = new ValueBox<Point>(new Point { X = value, Y = 2 });
            return box.Get().X + Pick<Point>(box.Get(), default).Y;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static T Pick<T>(T first, T second) where T : struct => Seed == 0 ? first : second;

        [UnmanagedCallersOnly(EntryPoint = "probe_nullable_box")]
        private static int NullableBox(int value)
        {
            int? maybe = value < 0 ? null : value;
            object boxed = maybe;
            int? back = (int?)boxed;
            return back ?? -1;
        }

        private static int Double(int value) => value * 2;
    }
}
