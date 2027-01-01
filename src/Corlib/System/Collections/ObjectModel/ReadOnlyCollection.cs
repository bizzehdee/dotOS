using System.Collections.Generic;

namespace System.Collections.ObjectModel
{
    /// <summary>A list that only its owner can change.</summary>
    public class ReadOnlyCollection<T> : IReadOnlyList<T>, IList<T>
    {
        private readonly IList<T> _list;

        public ReadOnlyCollection(IList<T> list) => _list = list ?? throw new ArgumentNullException(nameof(list));

        public int Count => _list.Count;

        public bool IsReadOnly => true;

        public T this[int index] => _list[index];

        T IList<T>.this[int index]
        {
            get => _list[index];
            set => throw new NotSupportedException();
        }

        public bool Contains(T value) => _list.Contains(value);

        public void CopyTo(T[] array, int index) => _list.CopyTo(array, index);

        public int IndexOf(T value) => _list.IndexOf(value);

        public IEnumerator<T> GetEnumerator() => _list.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _list.GetEnumerator();

        void ICollection<T>.Add(T value) => throw new NotSupportedException();

        void ICollection<T>.Clear() => throw new NotSupportedException();

        bool ICollection<T>.Remove(T value) => throw new NotSupportedException();

        void IList<T>.Insert(int index, T value) => throw new NotSupportedException();

        void IList<T>.RemoveAt(int index) => throw new NotSupportedException();
    }
}
