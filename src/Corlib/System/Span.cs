using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System
{
    public readonly ref struct Span<T>
    {
        private readonly ref T _reference;
        private readonly int _length;

#if SAFE_SURFACE
        internal unsafe Span(void* pointer, int length)
#else
        public unsafe Span(void* pointer, int length)
#endif
        {
            if (length < 0)
                ThrowHelpers.ThrowArgumentOutOfRangeException();
            _reference = ref Unsafe.AsRef<T>(pointer);
            _length = length;
        }

        public Span(T[] array)
        {
            if (array == null)
            {
                this = default;
                return;
            }

            // A T[] variable may hold an array of a type derived from T, and storing a T through the span
            // would then break type safety. .NET compares the array's type with T[]; this corlib has no way
            // to name T[]'s MethodTable, so such spans are refused outright (use the array's own indexer,
            // which checks each store).
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                ThrowHelpers.ThrowArrayTypeMismatchException();

            _reference = ref Unsafe.As<byte, T>(ref array.GetRawData());
            _length = array.Length;
        }

        internal Span(ref T reference, int length)
        {
            _reference = ref reference;
            _length = length;
        }


        public static Span<T> Empty => default;

        /// <summary>A new array holding the span's items (#44).</summary>
        public T[] ToArray()
        {
            var array = new T[_length];
            CopyTo(array);
            return array;
        }

        public Enumerator GetEnumerator() => new Enumerator(this);

        /// <summary>For <c>foreach</c> over the span (#44).</summary>
        public ref struct Enumerator
        {
            private readonly Span<T> _span;
            private int _index;

            internal Enumerator(Span<T> span)
            {
                _span = span;
                _index = -1;
            }

            public bool MoveNext() => ++_index < _span.Length;

            public ref T Current => ref _span[_index];
        }

        /// <summary>An array converts to a span over all of it, as in the BCL (#44); arrays of references are refused (see the constructor).</summary>
        public static implicit operator Span<T>(T[] array) => new(array);

        public int Length => _length;

        internal ref T Reference => ref _reference;

        public bool IsEmpty => _length == 0;

        public ref T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_length)
                    ThrowHelpers.ThrowIndexOutOfRangeException();
                return ref Unsafe.Add(ref _reference, (nint)(uint)index);
            }
        }

        public Span<T> Slice(int start)
        {
            if ((uint)start > (uint)_length)
                ThrowHelpers.ThrowArgumentOutOfRangeException();
            return new Span<T>(ref Unsafe.Add(ref _reference, (nint)(uint)start), _length - start);
        }

        public Span<T> Slice(int start, int length)
        {
            if ((ulong)(uint)start + (ulong)(uint)length > (ulong)(uint)_length)
                ThrowHelpers.ThrowArgumentOutOfRangeException();
            return new Span<T>(ref Unsafe.Add(ref _reference, (nint)(uint)start), length);
        }

        // Element by element, so a T holding references is stored through the write barrier, and in the
        // direction that keeps an overlapping source intact.
        public void CopyTo(Span<T> destination)
        {
            if (!TryCopyTo(destination))
                ThrowHelpers.ThrowArgumentException();
        }

        public bool TryCopyTo(Span<T> destination)
        {
            if ((uint)_length > (uint)destination._length)
                return false;
            SpanCopy.Copy(ref _reference, ref destination._reference, _length);
            return true;
        }

        public void Fill(T value)
        {
            for (var i = 0; i < _length; i++)
                Unsafe.Add(ref _reference, (nint)(uint)i) = value;
        }

        public void Clear()
        {
            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                SpanHelpers.ClearWithoutReferences(ref Unsafe.As<T, byte>(ref _reference), (nuint)(uint)_length * (nuint)Unsafe.SizeOf<T>());
                return;
            }

            for (var i = 0; i < _length; i++)
                Unsafe.Add(ref _reference, (nint)(uint)i) = default;
        }

        public static implicit operator ReadOnlySpan<T>(Span<T> span) => new ReadOnlySpan<T>(ref span._reference, span._length);
    }
}
