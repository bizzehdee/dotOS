using Internal.Runtime.CompilerHelpers;

namespace System.Collections.Generic
{
    /// <summary>A set (#44), kept as a dictionary whose values carry nothing.</summary>
    public class HashSet<T> : IReadOnlyCollection<T>
    {
        private readonly Dictionary<T, bool> _items;

        public HashSet()
        {
            _items = new Dictionary<T, bool>();
        }

        public HashSet(IEqualityComparer<T> comparer)
        {
            _items = new Dictionary<T, bool>(comparer);
        }

        public int Count => _items.Count;

        public bool Add(T item) => _items.TryAdd(item, true);

        public bool Contains(T item) => _items.ContainsKey(item);

        public bool Remove(T item) => _items.Remove(item);

        public void Clear() => _items.Clear();

        public Dictionary<T, bool>.KeyEnumerator GetEnumerator() => _items.Keys.GetEnumerator();

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => _items.Keys.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _items.Keys.GetEnumerator();
    }

    /// <summary>A first-in first-out queue (#44) on a circular array. Taking from an empty queue is an unhandled failure; use <see cref="TryDequeue"/>.</summary>
    public class Queue<T> : IReadOnlyCollection<T>
    {
        private T[] _items = Array.Empty<T>();
        private int _head;
        private int _size;

        public int Count => _size;

        public void Enqueue(T item)
        {
            if (_size == _items.Length)
            {
                var items = new T[_items.Length == 0 ? 4 : _items.Length * 2];
                for (var i = 0; i < _size; i++)
                    items[i] = _items[(_head + i) % _items.Length];
                _items = items;
                _head = 0;
            }

            _items[(_head + _size) % _items.Length] = item;
            _size++;
        }

        public T Dequeue()
        {
            if (!TryDequeue(out var item))
                FailFast.Because(ExceptionKind.InvalidOperation, "Queue.Dequeue: the queue is empty");
            return item;
        }

        public bool TryDequeue(out T item)
        {
            if (_size == 0)
            {
                item = default;
                return false;
            }

            item = _items[_head];
            _items[_head] = default;
            _head = (_head + 1) % _items.Length;
            _size--;
            return true;
        }

        public T Peek()
        {
            if (_size == 0)
                FailFast.Because(ExceptionKind.InvalidOperation, "Queue.Peek: the queue is empty");
            return _items[_head];
        }

        public bool TryPeek(out T item)
        {
            item = _size == 0 ? default : _items[_head];
            return _size != 0;
        }

        public void Clear()
        {
            for (var i = 0; i < _size; i++)
                _items[(_head + i) % _items.Length] = default;
            _head = 0;
            _size = 0;
        }

        public IEnumerator<T> GetEnumerator()
        {
            var copy = new List<T>(_size);
            for (var i = 0; i < _size; i++)
                copy.Add(_items[(_head + i) % _items.Length]);
            return copy.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A last-in first-out stack (#44). Taking from an empty stack is an unhandled failure; use <see cref="TryPop"/>.</summary>
    public class Stack<T> : IReadOnlyCollection<T>
    {
        private readonly List<T> _items = new List<T>();

        public int Count => _items.Count;

        public void Push(T item) => _items.Add(item);

        public T Pop()
        {
            if (!TryPop(out var item))
                FailFast.Because(ExceptionKind.InvalidOperation, "Stack.Pop: the stack is empty");
            return item;
        }

        public bool TryPop(out T item)
        {
            if (_items.Count == 0)
            {
                item = default;
                return false;
            }

            item = _items[_items.Count - 1];
            _items.RemoveAt(_items.Count - 1);
            return true;
        }

        public T Peek()
        {
            if (_items.Count == 0)
                FailFast.Because(ExceptionKind.InvalidOperation, "Stack.Peek: the stack is empty");
            return _items[_items.Count - 1];
        }

        public void Clear() => _items.Clear();

        public IEnumerator<T> GetEnumerator()
        {
            var copy = new List<T>(_items.Count);
            for (var i = _items.Count - 1; i >= 0; i--)
                copy.Add(_items[i]);
            return copy.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
