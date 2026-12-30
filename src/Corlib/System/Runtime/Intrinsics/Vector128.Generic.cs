using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace System.Runtime.Intrinsics
{
    /// <summary>
    /// Sixteen bytes as integers of one type, on which each operation works at once. The compiler knows this type by its name, and puts instructions in the place of its
    /// operators where the machine has them: SSE and NEON. The bodies here are for riscv64, and give the same.
    /// </summary>
    [Intrinsic]
    [StructLayout(LayoutKind.Sequential, Size = Vector128.Size)]
    public readonly struct Vector128<T>
    {
        private readonly ulong _lower;
        private readonly ulong _upper;

        internal Vector128(ulong lower, ulong upper)
        {
            _lower = lower;
            _upper = upper;
        }

        public static int Count => Vector128.Size / Unsafe.SizeOf<T>();

        public static Vector128<T> Zero
        {
            [Intrinsic]
            get => default;
        }

        internal ulong Lower => _lower;

        internal ulong Upper => _upper;

        [Intrinsic]
        public static Vector128<T> operator +(Vector128<T> left, Vector128<T> right)
        {
            Vector128<T> result = default;
            for (var i = 0; i < Count; i++)
                Vector128.At(ref result, i) = Lane<T>.From(Lane<T>.Bits(Vector128.At(ref left, i)) + Lane<T>.Bits(Vector128.At(ref right, i)));
            return result;
        }

        /// <summary>The lower half of each product.</summary>
        [Intrinsic]
        public static Vector128<T> operator *(Vector128<T> left, Vector128<T> right)
        {
            Vector128<T> result = default;
            for (var i = 0; i < Count; i++)
                Vector128.At(ref result, i) = Lane<T>.From(Lane<T>.Bits(Vector128.At(ref left, i)) * Lane<T>.Bits(Vector128.At(ref right, i)));
            return result;
        }

        [Intrinsic]
        public static Vector128<T> operator &(Vector128<T> left, Vector128<T> right) => new Vector128<T>(left._lower & right._lower, left._upper & right._upper);

        [Intrinsic]
        public static Vector128<T> operator |(Vector128<T> left, Vector128<T> right) => new Vector128<T>(left._lower | right._lower, left._upper | right._upper);

        [Intrinsic]
        public static Vector128<T> operator ~(Vector128<T> value) => new Vector128<T>(~value._lower, ~value._upper);

        [Intrinsic]
        public static Vector128<T> operator <<(Vector128<T> value, int count)
        {
            Vector128<T> result = default;
            count &= (Unsafe.SizeOf<T>() * 8) - 1;
            for (var i = 0; i < Count; i++)
                Vector128.At(ref result, i) = Lane<T>.From(Lane<T>.Bits(Vector128.At(ref value, i)) << count);
            return result;
        }

        /// <summary>Zeros come in from above, also for a type with a sign.</summary>
        [Intrinsic]
        public static Vector128<T> operator >>>(Vector128<T> value, int count)
        {
            Vector128<T> result = default;
            count &= (Unsafe.SizeOf<T>() * 8) - 1;
            for (var i = 0; i < Count; i++)
                Vector128.At(ref result, i) = Lane<T>.From(Lane<T>.Bits(Vector128.At(ref value, i)) >> count);
            return result;
        }

        [Intrinsic]
        public static bool operator ==(Vector128<T> left, Vector128<T> right) => left._lower == right._lower && left._upper == right._upper;

        [Intrinsic]
        public static bool operator !=(Vector128<T> left, Vector128<T> right) => left._lower != right._lower || left._upper != right._upper;

        public override bool Equals(object obj) => obj is Vector128<T> other && this == other;

        public override int GetHashCode() => (_lower ^ (_upper * 31)).GetHashCode();
    }

    /// <summary>One element, for the bodies that the compiler does not replace.</summary>
    internal static class Lane<T>
    {
        /// <summary>Without its sign.</summary>
        public static ulong Bits(T value) => Unsafe.SizeOf<T>() switch
        {
            1 => Unsafe.As<T, byte>(ref value),
            2 => Unsafe.As<T, ushort>(ref value),
            4 => Unsafe.As<T, uint>(ref value),
            _ => Unsafe.As<T, ulong>(ref value),
        };

        /// <summary>From the lowest bits.</summary>
        public static T From(ulong bits)
        {
            // The lowest byte is the first one on every machine this runs on.
            return Unsafe.As<ulong, T>(ref bits);
        }

        public static bool IsLess(T left, T right)
        {
            if (default(T) is not (sbyte or short or int or long))
                return Bits(left) < Bits(right);
            var above = 64 - (Unsafe.SizeOf<T>() * 8);
            return (long)(Bits(left) << above) < (long)(Bits(right) << above);
        }
    }
}
