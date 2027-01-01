using Internal.Runtime.CompilerHelpers;

namespace System.Collections.Generic
{
    /// <summary>
    /// A growable array (#44), the BCL's common members. An index out of range is an unhandled failure, as .NET's
    /// exception would be; there is no exception dispatch yet. Enumerating while changing the list is not detected.
    /// </summary>
    public class List<T> : IList<T>, IReadOnlyList<T>
    {
        private const int DefaultCapacity = 4;

        private T[] _items;
        private int _size;

        public List()
        {
            _items = Array.Empty<T>();
        }

        public List(int capacity)
        {
            if (capacity < 0)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "List: negative capacity");
            _items = capacity == 0 ? Array.Empty<T>() : new T[capacity];
        }

        public List(IEnumerable<T> collection)
            : this()
        {
            AddRange(collection);
        }

        public int Count => _size;

        public bool IsReadOnly => false;

        public int Capacity
        {
            get => _items.Length;
            set
            {
                if (value < _size)
                    FailFast.Because(ExceptionKind.ArgumentOutOfRange, "List.Capacity: below the count");
                if (value == _items.Length)
                    return;
                var items = new T[value];
                for (var i = 0; i < _size; i++)
                    items[i] = _items[i];
                _items = items;
            }
        }

        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_size)
                    FailFast.Because(ExceptionKind.ArgumentOutOfRange, "List: index out of range");
                return _items[index];
            }

            set
            {
                if ((uint)index >= (uint)_size)
                    FailFast.Because(ExceptionKind.ArgumentOutOfRange, "List: index out of range");
                _items[index] = value;
            }
        }

        public void Add(T item)
        {
            if (_size == _items.Length)
                Grow(_size + 1);
            _items[_size++] = item;
        }

        public void AddRange(IEnumerable<T> collection)
        {
            if (collection is List<T> list)
            {
                AddRange(list._items, list._size);
                return;
            }

            foreach (var item in collection)
                Add(item);
        }

        public void AddRange(T[] items) => AddRange(items, items.Length);

        public void Insert(int index, T item)
        {
            if ((uint)index > (uint)_size)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "List.Insert: index out of range");
            if (_size == _items.Length)
                Grow(_size + 1);
            for (var i = _size; i > index; i--)
                _items[i] = _items[i - 1];
            _items[index] = item;
            _size++;
        }

        public bool Remove(T item)
        {
            var index = IndexOf(item);
            if (index < 0)
                return false;
            RemoveAt(index);
            return true;
        }

        public void RemoveAt(int index)
        {
            if ((uint)index >= (uint)_size)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "List.RemoveAt: index out of range");
            _size--;
            for (var i = index; i < _size; i++)
                _items[i] = _items[i + 1];
            _items[_size] = default;
        }

        public void RemoveRange(int index, int count)
        {
            if (index < 0 || count < 0 || index > _size - count)
                FailFast.Because(ExceptionKind.Argument, "List.RemoveRange: out of range");
            for (var i = index; i + count < _size; i++)
                _items[i] = _items[i + count];
            for (var i = _size - count; i < _size; i++)
                _items[i] = default;
            _size -= count;
        }

        public int RemoveAll(Predicate<T> match)
        {
            var kept = 0;
            for (var i = 0; i < _size; i++)
            {
                if (!match(_items[i]))
                    _items[kept++] = _items[i];
            }

            var removed = _size - kept;
            for (var i = kept; i < _size; i++)
                _items[i] = default;
            _size = kept;
            return removed;
        }

        public void Clear()
        {
            for (var i = 0; i < _size; i++)
                _items[i] = default;
            _size = 0;
        }

        public int IndexOf(T item)
        {
            var comparer = EqualityComparer<T>.Default;
            for (var i = 0; i < _size; i++)
            {
                if (comparer.Equals(_items[i], item))
                    return i;
            }

            return -1;
        }

        public bool Contains(T item) => IndexOf(item) >= 0;

        public T Find(Predicate<T> match)
        {
            for (var i = 0; i < _size; i++)
            {
                if (match(_items[i]))
                    return _items[i];
            }

            return default;
        }

        public int FindIndex(Predicate<T> match)
        {
            for (var i = 0; i < _size; i++)
            {
                if (match(_items[i]))
                    return i;
            }

            return -1;
        }

        public bool Exists(Predicate<T> match) => FindIndex(match) >= 0;

        public void ForEach(Action<T> action)
        {
            for (var i = 0; i < _size; i++)
                action(_items[i]);
        }

        public void Reverse()
        {
            for (int i = 0, j = _size - 1; i < j; i++, j--)
            {
                var item = _items[i];
                _items[i] = _items[j];
                _items[j] = item;
            }
        }

        public void Sort() => SortHelper<T>.Sort(_items, 0, _size, Comparer<T>.Default);

        public void Sort(IComparer<T> comparer) => SortHelper<T>.Sort(_items, 0, _size, comparer ?? Comparer<T>.Default);

        public void Sort(Comparison<T> comparison) => SortHelper<T>.Sort(_items, 0, _size, comparison);

        public T[] ToArray()
        {
            var array = new T[_size];
            for (var i = 0; i < _size; i++)
                array[i] = _items[i];
            return array;
        }

        public void CopyTo(T[] array, int arrayIndex)
        {
            if (arrayIndex < 0 || arrayIndex > array.Length - _size)
                FailFast.Because(ExceptionKind.Argument, "List.CopyTo: out of range");
            for (var i = 0; i < _size; i++)
                array[arrayIndex + i] = _items[i];
        }

        public Enumerator GetEnumerator() => new Enumerator(this);

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);

        IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

        private void AddRange(T[] items, int count)
        {
            if (_size + count > _items.Length)
                Grow(_size + count);
            for (var i = 0; i < count; i++)
                _items[_size + i] = items[i];
            _size += count;
        }

        private void Grow(int needed)
        {
            var capacity = _items.Length == 0 ? DefaultCapacity : _items.Length * 2;
            Capacity = capacity < needed ? needed : capacity;
        }

        public struct Enumerator : IEnumerator<T>
        {
            private readonly List<T> _list;
            private int _index;

            internal Enumerator(List<T> list)
            {
                _list = list;
                _index = -1;
            }

            public T Current => _list._items[_index];

            object IEnumerator.Current => Current;

            public bool MoveNext() => ++_index < _list._size;

            public void Reset() => _index = -1;

            public void Dispose()
            {
            }
        }
    }
}
