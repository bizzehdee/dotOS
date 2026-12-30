using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System.Runtime.Intrinsics
{
    /// <summary>
    /// Makes and changes <see cref="Vector128{T}"/> (#100): as much of .NET's as blending pixels needs, for integers. Reading from and writing to spans is checked, so safe code can use
    /// all of it.
    /// </summary>
    public static class Vector128
    {
        internal const int Size = 16;

        /// <summary>Whether there are instructions for it: on x64 and arm64. Without them an ordinary loop is faster.</summary>
        public static bool IsHardwareAccelerated
        {
            [Intrinsic]
            get => false;
        }

        [Intrinsic]
        public static Vector128<byte> Create(byte value) => Filled(value * 0x0101_0101_0101_0101UL).As<ulong, byte>();

        [Intrinsic]
        public static Vector128<ushort> Create(ushort value) => Filled(value * 0x0001_0001_0001_0001UL).As<ulong, ushort>();

        [Intrinsic]
        public static Vector128<uint> Create(uint value) => Filled(value * 0x0000_0001_0000_0001UL).As<ulong, uint>();

        [Intrinsic]
        public static Vector128<uint> Create(uint first, uint second, uint third, uint fourth) =>
            new Vector128<uint>(first | (ulong)second << 32, third | (ulong)fourth << 32);

        /// <summary>From the first elements of <paramref name="values"/>, which must have enough of them.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Create<T>(ReadOnlySpan<T> values)
        {
            if (values.Length < Vector128<T>.Count)
                ThrowHelpers.ThrowArgumentOutOfRangeException();
            return LoadUnsafe(ref values.Reference);
        }

        /// <summary>To the first elements of <paramref name="destination"/>, which must have enough of them.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void CopyTo<T>(this Vector128<T> vector, Span<T> destination)
        {
            if (destination.Length < Vector128<T>.Count)
                ThrowHelpers.ThrowArgumentException();
            vector.StoreUnsafe(ref destination.Reference);
        }

        /// <summary>The same bits as elements of another type.</summary>
        [Intrinsic]
        public static Vector128<TTo> As<TFrom, TTo>(this Vector128<TFrom> vector) => new Vector128<TTo>(vector.Lower, vector.Upper);

        [Intrinsic]
        public static Vector128<byte> AsByte<T>(this Vector128<T> vector) => vector.As<T, byte>();

        [Intrinsic]
        public static Vector128<ushort> AsUInt16<T>(this Vector128<T> vector) => vector.As<T, ushort>();

        [Intrinsic]
        public static Vector128<uint> AsUInt32<T>(this Vector128<T> vector) => vector.As<T, uint>();

        /// <summary>The first eight, with twice the bits.</summary>
        [Intrinsic]
        public static Vector128<ushort> WidenLower(Vector128<byte> source) => Widen(source, 0);

        /// <summary>The last eight.</summary>
        [Intrinsic]
        public static Vector128<ushort> WidenUpper(Vector128<byte> source) => Widen(source, Vector128<ushort>.Count);

        /// <summary>The lower half of each element, those of <paramref name="lower"/> first.</summary>
        [Intrinsic]
        public static Vector128<byte> Narrow(Vector128<ushort> lower, Vector128<ushort> upper)
        {
            Vector128<byte> result = default;
            for (var i = 0; i < Vector128<ushort>.Count; i++)
            {
                At(ref result, i) = (byte)At(ref lower, i);
                At(ref result, i + Vector128<ushort>.Count) = (byte)At(ref upper, i);
            }

            return result;
        }

        /// <summary>All bits of an element are set where <paramref name="left"/> is less, and none elsewhere.</summary>
        [Intrinsic]
        public static Vector128<T> LessThan<T>(Vector128<T> left, Vector128<T> right)
        {
            Vector128<T> result = default;
            for (var i = 0; i < Vector128<T>.Count; i++)
                At(ref result, i) = Lane<T>.From(Lane<T>.IsLess(At(ref left, i), At(ref right, i)) ? ulong.MaxValue : 0);
            return result;
        }

        internal static ref T At<T>(ref Vector128<T> vector, int index) => ref Unsafe.Add(ref Unsafe.As<Vector128<T>, T>(ref vector), index);

        // Of any alignment. Element by element here, as not every machine can load others.
        [Intrinsic]
        internal static Vector128<T> LoadUnsafe<T>(ref readonly T source)
        {
            Vector128<T> result = default;
            for (var i = 0; i < Vector128<T>.Count; i++)
                At(ref result, i) = Unsafe.Add(ref Unsafe.AsRef(in source), i);
            return result;
        }

        [Intrinsic]
        internal static void StoreUnsafe<T>(this Vector128<T> source, ref T destination)
        {
            for (var i = 0; i < Vector128<T>.Count; i++)
                Unsafe.Add(ref destination, i) = At(ref source, i);
        }

        private static Vector128<ulong> Filled(ulong half) => new Vector128<ulong>(half, half);

        private static Vector128<ushort> Widen(Vector128<byte> source, int from)
        {
            Vector128<ushort> result = default;
            for (var i = 0; i < Vector128<ushort>.Count; i++)
                At(ref result, i) = At(ref source, from + i);
            return result;
        }
    }
}
