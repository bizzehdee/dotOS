using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System
{
    public abstract class Array
    {
        // The runtime's array header after the MethodTable pointer: a 32-bit length, then padding to 8 bytes.
#pragma warning disable CS0169, CS0649
        private readonly int _length;
        private readonly int _padding;
#pragma warning restore CS0169, CS0649

        public int Length => _length;

        internal ref byte GetRawData() => ref Unsafe.As<RawArrayData>(this).Data;

        /// <summary>The one empty array of <typeparamref name="T"/> (#44).</summary>
        public static T[] Empty<T>() => EmptyArray<T>.Value;

        public static void Resize<T>(ref T[] array, int newSize)
        {
            if (newSize < 0)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "Array.Resize: negative size");
            var resized = new T[newSize];
            if (array != null)
            {
                var count = array.Length < newSize ? array.Length : newSize;
                for (var i = 0; i < count; i++)
                    resized[i] = array[i];
            }

            array = resized;
        }

        public static int IndexOf<T>(T[] array, T value)
        {
            var comparer = EqualityComparer<T>.Default;
            for (var i = 0; i < array.Length; i++)
            {
                if (comparer.Equals(array[i], value))
                    return i;
            }

            return -1;
        }

        public static void Reverse<T>(T[] array)
        {
            for (int i = 0, j = array.Length - 1; i < j; i++, j--)
            {
                var item = array[i];
                array[i] = array[j];
                array[j] = item;
            }
        }

        public static void Sort<T>(T[] array) => SortHelper<T>.Sort(array, 0, array.Length, Comparer<T>.Default);

        public static void Sort<T>(T[] array, IComparer<T> comparer) => SortHelper<T>.Sort(array, 0, array.Length, comparer ?? Comparer<T>.Default);

        public static void Sort<T>(T[] array, Comparison<T> comparison) => SortHelper<T>.Sort(array, 0, array.Length, comparison);

        public static void Copy(Array sourceArray, Array destinationArray, int length) => Copy(sourceArray, 0, destinationArray, 0, length);

        /// <summary>
        /// Copies elements between arrays of the same type (#44), overlapping or not. Arrays of different types are not
        /// converted between, as .NET would for primitives: that is an unhandled failure.
        /// </summary>
        public static unsafe void Copy(Array sourceArray, int sourceIndex, Array destinationArray, int destinationIndex, int length)
        {
            if (sourceArray == null || destinationArray == null)
                FailFast.Because(ExceptionKind.ArgumentNull, "Array.Copy: null array");
            object source = sourceArray;
            object destination = destinationArray;
            var type = *(nint*)Unsafe.As<object, nint>(ref source);
            if (type != *(nint*)Unsafe.As<object, nint>(ref destination))
                FailFast.Because(ExceptionKind.ArrayTypeMismatch, "Array.Copy: the arrays' types differ");
            if (sourceIndex < 0 || destinationIndex < 0 || length < 0
                || sourceIndex > sourceArray.Length - length || destinationIndex > destinationArray.Length - length)
                FailFast.Because(ExceptionKind.Argument, "Array.Copy: out of range");

            var elementBytes = (nuint)(*(uint*)type & 0xFFFF);
            SpanHelpers.Memmove(
                ref Unsafe.AddByteOffset(ref destinationArray.GetRawData(), (nuint)destinationIndex * elementBytes),
                ref Unsafe.AddByteOffset(ref sourceArray.GetRawData(), (nuint)sourceIndex * elementBytes),
                (nuint)length * elementBytes);
        }

        public static unsafe void Clear(Array array, int index, int length)
        {
            if (array == null || index < 0 || length < 0 || index > array.Length - length)
                FailFast.Because(ExceptionKind.IndexOutOfRange, "Array.Clear: out of range");
            object self = array;
            var type = *(nint*)Unsafe.As<object, nint>(ref self);
            var elementBytes = (nuint)(*(uint*)type & 0xFFFF);
            SpanHelpers.ClearWithoutReferences(ref Unsafe.AddByteOffset(ref array.GetRawData(), (nuint)index * elementBytes), (nuint)length * elementBytes);
        }

        private static class EmptyArray<T>
        {
            public static readonly T[] Value = new T[0];
        }
    }

    /// <summary>
    /// Sorting (#44): insertion sort for short runs, heap sort above them, so every sort is O(n log n) and needs no extra
    /// memory. Not stable, as .NET's is not.
    /// </summary>
    internal static class SortHelper<T>
    {
        private const int InsertionLimit = 16;

        public static void Sort(T[] items, int start, int count, IComparer<T> comparer) => Sort(items, start, count, comparer.Compare);

        public static void Sort(T[] items, int start, int count, Comparison<T> compare)
        {
            if (count <= InsertionLimit)
            {
                for (var i = start + 1; i < start + count; i++)
                {
                    var item = items[i];
                    var j = i - 1;
                    while (j >= start && compare(items[j], item) > 0)
                    {
                        items[j + 1] = items[j];
                        j--;
                    }

                    items[j + 1] = item;
                }

                return;
            }

            for (var i = count / 2 - 1; i >= 0; i--)
                SiftDown(items, start, i, count, compare);
            for (var end = count - 1; end > 0; end--)
            {
                var top = items[start];
                items[start] = items[start + end];
                items[start + end] = top;
                SiftDown(items, start, 0, end, compare);
            }
        }

        private static void SiftDown(T[] items, int start, int root, int count, Comparison<T> compare)
        {
            var item = items[start + root];
            while (true)
            {
                var child = 2 * root + 1;
                if (child >= count)
                    break;
                if (child + 1 < count && compare(items[start + child + 1], items[start + child]) > 0)
                    child++;
                if (compare(items[start + child], item) <= 0)
                    break;
                items[start + root] = items[start + child];
                root = child;
            }

            items[start + root] = item;
        }
    }
}
