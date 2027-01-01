using Internal.Runtime.CompilerHelpers;

namespace System.Collections.Generic
{
    /// <summary>
    /// A hash table (#44) laid out as .NET's: buckets of indexes into an array of entries chained through <c>next</c>,
    /// with removed entries kept on a free list, sized to primes. Keys are compared with
    /// <see cref="EqualityComparer{T}.Default"/> unless a comparer is given; string keys hash with the per-process key, so
    /// they cannot be crafted to collide. A missing key read through the indexer is an unhandled failure; use
    /// <see cref="TryGetValue"/>.
    /// </summary>
    public class Dictionary<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
    {
        private int[] _buckets;
        private Entry[] _entries;
        private int _count;
        private int _freeList;
        private int _freeCount;
        private readonly IEqualityComparer<TKey> _comparer;

        public Dictionary()
            : this(0, null)
        {
        }

        public Dictionary(int capacity)
            : this(capacity, null)
        {
        }

        public Dictionary(IEqualityComparer<TKey> comparer)
            : this(0, comparer)
        {
        }

        public Dictionary(int capacity, IEqualityComparer<TKey> comparer)
        {
            if (capacity < 0)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "Dictionary: negative capacity");
            _comparer = comparer ?? EqualityComparer<TKey>.Default;
            _freeList = -1;
            if (capacity > 0)
                Initialise(capacity);
        }

        public int Count => _count - _freeCount;

        public KeyCollection Keys => new KeyCollection(this);

        public ValueCollection Values => new ValueCollection(this);

        public TValue this[TKey key]
        {
            get
            {
                var index = FindEntry(key);
                if (index < 0)
                    return FailFast.Because<TValue>(ExceptionKind.KeyNotFound, "Dictionary: key not found");
                return _entries[index].Value;
            }

            set => Insert(key, value, overwrite: true);
        }

        public void Add(TKey key, TValue value)
        {
            if (!Insert(key, value, overwrite: false))
                FailFast.Because(ExceptionKind.Argument, "Dictionary.Add: the key is already there");
        }

        public bool TryAdd(TKey key, TValue value) => Insert(key, value, overwrite: false);

        public bool ContainsKey(TKey key) => FindEntry(key) >= 0;

        public bool ContainsValue(TValue value)
        {
            var comparer = EqualityComparer<TValue>.Default;
            for (var i = 0; i < _count; i++)
            {
                if (_entries[i].Next >= -1 && comparer.Equals(_entries[i].Value, value))
                    return true;
            }

            return false;
        }

        public bool TryGetValue(TKey key, out TValue value)
        {
            var index = FindEntry(key);
            if (index < 0)
            {
                value = default;
                return false;
            }

            value = _entries[index].Value;
            return true;
        }

        public bool Remove(TKey key) => Remove(key, out _);

        public bool Remove(TKey key, out TValue value)
        {
            value = default;
            if (key == null)
                return FailFast.Because<bool>(ExceptionKind.ArgumentNull, "Dictionary: null key");
            if (_buckets == null)
                return false;
            var hash = _comparer.GetHashCode(key) & 0x7FFF_FFFF;
            ref var bucket = ref _buckets[hash % _buckets.Length];
            var previous = -1;
            for (var i = bucket - 1; i >= 0; previous = i, i = _entries[i].Next)
            {
                ref var entry = ref _entries[i];
                if (entry.HashCode != hash || !_comparer.Equals(entry.Key, key))
                    continue;
                if (previous < 0)
                    bucket = entry.Next + 1;
                else
                    _entries[previous].Next = entry.Next;
                value = entry.Value;
                entry.Next = FreeListEnd - _freeList;
                entry.Key = default;
                entry.Value = default;
                _freeList = i;
                _freeCount++;
                return true;
            }

            return false;
        }

        public void Clear()
        {
            if (_count == 0)
                return;
            for (var i = 0; i < _buckets.Length; i++)
                _buckets[i] = 0;
            for (var i = 0; i < _count; i++)
                _entries[i] = default;
            _count = 0;
            _freeList = -1;
            _freeCount = 0;
        }

        public Enumerator GetEnumerator() => new Enumerator(this);

        IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() => new Enumerator(this);

        IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

        // A removed entry's Next holds FreeListEnd minus the next free index, so it is below -1: live entries' are -1 or more.
        private const int FreeListEnd = -3;

        private int FindEntry(TKey key)
        {
            if (key == null)
                return FailFast.Because<int>(ExceptionKind.ArgumentNull, "Dictionary: null key");
            if (_buckets == null)
                return -1;
            var hash = _comparer.GetHashCode(key) & 0x7FFF_FFFF;
            for (var i = _buckets[hash % _buckets.Length] - 1; i >= 0; i = _entries[i].Next)
            {
                if (_entries[i].HashCode == hash && _comparer.Equals(_entries[i].Key, key))
                    return i;
            }

            return -1;
        }

        private bool Insert(TKey key, TValue value, bool overwrite)
        {
            if (key == null)
                return FailFast.Because<bool>(ExceptionKind.ArgumentNull, "Dictionary: null key");
            if (_buckets == null)
                Initialise(0);
            var hash = _comparer.GetHashCode(key) & 0x7FFF_FFFF;
            for (var i = _buckets[hash % _buckets.Length] - 1; i >= 0; i = _entries[i].Next)
            {
                if (_entries[i].HashCode != hash || !_comparer.Equals(_entries[i].Key, key))
                    continue;
                if (!overwrite)
                    return false;
                _entries[i].Value = value;
                return true;
            }

            int index;
            if (_freeCount > 0)
            {
                index = _freeList;
                _freeList = FreeListEnd - _entries[index].Next;
                _freeCount--;
            }
            else
            {
                if (_count == _entries.Length)
                    Resize(HashHelpers.ExpandPrime(_count));
                index = _count++;
            }

            ref var bucket = ref _buckets[hash % _buckets.Length];
            ref var entry = ref _entries[index];
            entry.HashCode = hash;
            entry.Next = bucket - 1;
            entry.Key = key;
            entry.Value = value;
            bucket = index + 1;
            return true;
        }

        private void Initialise(int capacity)
        {
            var size = HashHelpers.GetPrime(capacity);
            _buckets = new int[size];
            _entries = new Entry[size];
            _freeList = -1;
        }

        private void Resize(int size)
        {
            var entries = new Entry[size];
            for (var i = 0; i < _count; i++)
                entries[i] = _entries[i];
            _buckets = new int[size];
            for (var i = 0; i < _count; i++)
            {
                if (entries[i].Next < -1)
                    continue;
                ref var bucket = ref _buckets[entries[i].HashCode % size];
                entries[i].Next = bucket - 1;
                bucket = i + 1;
            }

            _entries = entries;
        }

        private struct Entry
        {
            public int HashCode;
            public int Next;
            public TKey Key;
            public TValue Value;
        }

        public struct Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>
        {
            private readonly Dictionary<TKey, TValue> _dictionary;
            private int _index;
            private KeyValuePair<TKey, TValue> _current;

            internal Enumerator(Dictionary<TKey, TValue> dictionary)
            {
                _dictionary = dictionary;
                _index = 0;
                _current = default;
            }

            public KeyValuePair<TKey, TValue> Current => _current;

            object IEnumerator.Current => _current;

            public bool MoveNext()
            {
                while (_index < _dictionary._count)
                {
                    ref var entry = ref _dictionary._entries[_index++];
                    if (entry.Next >= -1)
                    {
                        _current = new KeyValuePair<TKey, TValue>(entry.Key, entry.Value);
                        return true;
                    }
                }

                _current = default;
                return false;
            }

            public void Reset() => _index = 0;

            public void Dispose()
            {
            }
        }

        public readonly struct KeyCollection : IReadOnlyCollection<TKey>
        {
            private readonly Dictionary<TKey, TValue> _dictionary;

            internal KeyCollection(Dictionary<TKey, TValue> dictionary) => _dictionary = dictionary;

            public int Count => _dictionary.Count;

            public KeyEnumerator GetEnumerator() => new KeyEnumerator(_dictionary);

            IEnumerator<TKey> IEnumerable<TKey>.GetEnumerator() => new KeyEnumerator(_dictionary);

            IEnumerator IEnumerable.GetEnumerator() => new KeyEnumerator(_dictionary);
        }

        public struct KeyEnumerator : IEnumerator<TKey>
        {
            private Enumerator _inner;

            internal KeyEnumerator(Dictionary<TKey, TValue> dictionary) => _inner = new Enumerator(dictionary);

            public TKey Current => _inner.Current.Key;

            object IEnumerator.Current => Current;

            public bool MoveNext() => _inner.MoveNext();

            public void Reset() => _inner.Reset();

            public void Dispose()
            {
            }
        }

        public readonly struct ValueCollection : IReadOnlyCollection<TValue>
        {
            private readonly Dictionary<TKey, TValue> _dictionary;

            internal ValueCollection(Dictionary<TKey, TValue> dictionary) => _dictionary = dictionary;

            public int Count => _dictionary.Count;

            public ValueEnumerator GetEnumerator() => new ValueEnumerator(_dictionary);

            IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => new ValueEnumerator(_dictionary);

            IEnumerator IEnumerable.GetEnumerator() => new ValueEnumerator(_dictionary);
        }

        public struct ValueEnumerator : IEnumerator<TValue>
        {
            private Enumerator _inner;

            internal ValueEnumerator(Dictionary<TKey, TValue> dictionary) => _inner = new Enumerator(dictionary);

            public TValue Current => _inner.Current.Value;

            object IEnumerator.Current => Current;

            public bool MoveNext() => _inner.MoveNext();

            public void Reset() => _inner.Reset();

            public void Dispose()
            {
            }
        }
    }

    /// <summary>Hash table sizes (#44): primes roughly doubling, as .NET's HashHelpers keeps.</summary>
    internal static class HashHelpers
    {
        private static readonly int[] s_primes =
        [
            3, 7, 11, 17, 23, 29, 37, 47, 59, 71, 89, 107, 131, 163, 197, 239, 293, 353, 431, 521, 631, 761, 919, 1103, 1327,
            1597, 1931, 2333, 2801, 3371, 4049, 4861, 5839, 7013, 8419, 10103, 12143, 14591, 17519, 21023, 25229, 30293, 36353,
            43627, 52361, 62851, 75431, 90523, 108631, 130363, 156437, 187751, 225307, 270371, 324449, 389357, 467237, 560689,
            672827, 807403, 968897, 1162687, 1395263, 1674319, 2009191, 2411033, 2893249, 3471899, 4166287, 4999559, 5999471,
            7199369,
        ];

        public static int GetPrime(int minimum)
        {
            for (var i = 0; i < s_primes.Length; i++)
            {
                if (s_primes[i] >= minimum)
                    return s_primes[i];
            }

            for (var candidate = minimum | 1; candidate < 0x7FFF_FFFF; candidate += 2)
            {
                if (IsPrime(candidate))
                    return candidate;
            }

            return minimum;
        }

        public static int ExpandPrime(int oldSize) => GetPrime(oldSize > 0x3FFF_FFFF ? 0x7FFF_FFFF : 2 * oldSize);

        private static bool IsPrime(int candidate)
        {
            for (var divisor = 3; divisor * divisor <= candidate; divisor += 2)
            {
                if (candidate % divisor == 0)
                    return false;
            }

            return true;
        }
    }
}
