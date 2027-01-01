using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System
{
    // ILC uses Array<T> as the base type of every single-dimensional T[], and gives each T[] the interfaces this class
    // implements (#47): so a T[] is an IEnumerable<T>, an IList<T> and an IReadOnlyList<T>, as C# expects. `this` is the
    // array itself. Its size cannot change, so the members that would change it are unhandled failures.
    public class Array<T> : Array, IList<T>, IReadOnlyList<T>
    {
        private T[] Items => Unsafe.As<T[]>(this);

        public int Count => Items.Length;

        public bool IsReadOnly => false;

        public T this[int index]
        {
            get => Items[index];
            set => Items[index] = value;
        }

        public IEnumerator<T> GetEnumerator() => new ArrayEnumerator(Items);

        IEnumerator IEnumerable.GetEnumerator() => new ArrayEnumerator(Items);

        public int IndexOf(T item) => Array.IndexOf(Items, item);

        public bool Contains(T item) => Array.IndexOf(Items, item) >= 0;

        public void CopyTo(T[] array, int arrayIndex)
        {
            var items = Items;
            if (arrayIndex < 0 || arrayIndex > array.Length - items.Length)
                FailFast.Because(ExceptionKind.Argument, "array CopyTo: out of range");
            for (var i = 0; i < items.Length; i++)
                array[arrayIndex + i] = items[i];
        }

        public void Add(T item) => FailFast.Because(ExceptionKind.NotSupported, "an array's size is fixed");

        public void Clear() => FailFast.Because(ExceptionKind.NotSupported, "an array's size is fixed");

        public void Insert(int index, T item) => FailFast.Because(ExceptionKind.NotSupported, "an array's size is fixed");

        public bool Remove(T item) => FailFast.Because<bool>(ExceptionKind.NotSupported, "an array's size is fixed");

        public void RemoveAt(int index) => FailFast.Because(ExceptionKind.NotSupported, "an array's size is fixed");

        private sealed class ArrayEnumerator : IEnumerator<T>
        {
            private readonly T[] _items;
            private int _index = -1;

            public ArrayEnumerator(T[] items) => _items = items;

            public T Current => _items[_index];

            object IEnumerator.Current => Current;

            public bool MoveNext() => ++_index < _items.Length;

            public void Reset() => _index = -1;

            public void Dispose()
            {
            }
        }
    }
}
