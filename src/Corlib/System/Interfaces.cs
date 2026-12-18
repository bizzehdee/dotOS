namespace System
{
    public interface IEquatable<T>
    {
        bool Equals(T other);
    }

    public interface IComparable<in T>
    {
        int CompareTo(T other);
    }

    public interface IDisposable
    {
        void Dispose();
    }

    /// <summary>Culture is not supported (#44): every format is the invariant one, and a provider is ignored.</summary>
    public interface IFormatProvider
    {
    }

    public interface IFormattable
    {
        string ToString(string format, IFormatProvider formatProvider);
    }

    public interface ISpanFormattable : IFormattable
    {
        bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider provider);
    }
}

namespace System
{
    /// <summary>Non-generic ordering, for <c>Comparer&lt;T&gt;</c>'s fallback (#44).</summary>
    public interface IComparable
    {
        int CompareTo(object obj);
    }
}
