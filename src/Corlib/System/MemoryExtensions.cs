namespace System
{
    /// <summary>Span searching, comparing and trimming (#44), ordinal: a culture-aware comparison acts as the ordinal one.</summary>
    public static class MemoryExtensions
    {
        public static ReadOnlySpan<char> AsSpan(this string text) =>
            (object)text == null ? default : new ReadOnlySpan<char>(ref System.Runtime.CompilerServices.Unsafe.AsRef(in text.GetPinnableReference()), text.Length);

        public static ReadOnlySpan<char> AsSpan(this string text, int start) => text.AsSpan().Slice(start);

        public static ReadOnlySpan<char> AsSpan(this string text, int start, int length) => text.AsSpan().Slice(start, length);

        public static Span<T> AsSpan<T>(this T[] array) => new Span<T>(array);

        public static Span<T> AsSpan<T>(this T[] array, int start) => new Span<T>(array).Slice(start);

        public static Span<T> AsSpan<T>(this T[] array, int start, int length) => new Span<T>(array).Slice(start, length);

        public static bool SequenceEqual<T>(this ReadOnlySpan<T> span, ReadOnlySpan<T> other) where T : IEquatable<T>
        {
            if (span.Length != other.Length)
                return false;
            for (var i = 0; i < span.Length; i++)
            {
                if (!span[i].Equals(other[i]))
                    return false;
            }

            return true;
        }

        public static bool SequenceEqual<T>(this Span<T> span, ReadOnlySpan<T> other) where T : IEquatable<T> =>
            SequenceEqual((ReadOnlySpan<T>)span, other);

        public static int SequenceCompareTo<T>(this ReadOnlySpan<T> span, ReadOnlySpan<T> other) where T : IComparable<T>
        {
            var length = span.Length < other.Length ? span.Length : other.Length;
            for (var i = 0; i < length; i++)
            {
                var result = span[i].CompareTo(other[i]);
                if (result != 0)
                    return result;
            }

            return span.Length - other.Length;
        }

        public static int IndexOf<T>(this ReadOnlySpan<T> span, T value) where T : IEquatable<T>
        {
            for (var i = 0; i < span.Length; i++)
            {
                if (span[i].Equals(value))
                    return i;
            }

            return -1;
        }

        public static int IndexOf<T>(this Span<T> span, T value) where T : IEquatable<T> => IndexOf((ReadOnlySpan<T>)span, value);

        public static int IndexOf<T>(this ReadOnlySpan<T> span, ReadOnlySpan<T> value) where T : IEquatable<T>
        {
            for (var i = 0; i + value.Length <= span.Length; i++)
            {
                if (span.Slice(i, value.Length).SequenceEqual(value))
                    return i;
            }

            return -1;
        }

        public static int LastIndexOf<T>(this ReadOnlySpan<T> span, T value) where T : IEquatable<T>
        {
            for (var i = span.Length - 1; i >= 0; i--)
            {
                if (span[i].Equals(value))
                    return i;
            }

            return -1;
        }

        public static int LastIndexOf<T>(this ReadOnlySpan<T> span, ReadOnlySpan<T> value) where T : IEquatable<T>
        {
            for (var i = span.Length - value.Length; i >= 0; i--)
            {
                if (span.Slice(i, value.Length).SequenceEqual(value))
                    return i;
            }

            return -1;
        }

        public static bool Contains<T>(this ReadOnlySpan<T> span, T value) where T : IEquatable<T> => span.IndexOf(value) >= 0;

        public static bool StartsWith<T>(this ReadOnlySpan<T> span, ReadOnlySpan<T> value) where T : IEquatable<T> =>
            value.Length <= span.Length && span.Slice(0, value.Length).SequenceEqual(value);

        public static bool EndsWith<T>(this ReadOnlySpan<T> span, ReadOnlySpan<T> value) where T : IEquatable<T> =>
            value.Length <= span.Length && span.Slice(span.Length - value.Length).SequenceEqual(value);

        public static bool Equals(this ReadOnlySpan<char> span, ReadOnlySpan<char> other, StringComparison comparisonType) =>
            span.Length == other.Length && span.CompareTo(other, comparisonType) == 0;

        public static int CompareTo(this ReadOnlySpan<char> span, ReadOnlySpan<char> other, StringComparison comparisonType)
        {
            var ignoreCase = IgnoresCase(comparisonType);
            var length = span.Length < other.Length ? span.Length : other.Length;
            for (var i = 0; i < length; i++)
            {
                var a = ignoreCase ? char.ToUpperInvariant(span[i]) : span[i];
                var b = ignoreCase ? char.ToUpperInvariant(other[i]) : other[i];
                if (a != b)
                    return a - b;
            }

            return span.Length - other.Length;
        }

        public static int IndexOf(this ReadOnlySpan<char> span, ReadOnlySpan<char> value, StringComparison comparisonType)
        {
            if (!IgnoresCase(comparisonType))
                return span.IndexOf(value);
            for (var i = 0; i + value.Length <= span.Length; i++)
            {
                if (span.Slice(i, value.Length).CompareTo(value, comparisonType) == 0)
                    return i;
            }

            return -1;
        }

        public static bool StartsWith(this ReadOnlySpan<char> span, ReadOnlySpan<char> value, StringComparison comparisonType) =>
            value.Length <= span.Length && span.Slice(0, value.Length).CompareTo(value, comparisonType) == 0;

        public static bool EndsWith(this ReadOnlySpan<char> span, ReadOnlySpan<char> value, StringComparison comparisonType) =>
            value.Length <= span.Length && span.Slice(span.Length - value.Length).CompareTo(value, comparisonType) == 0;

        public static ReadOnlySpan<char> Trim(this ReadOnlySpan<char> span) => span.TrimStart().TrimEnd();

        public static ReadOnlySpan<char> TrimStart(this ReadOnlySpan<char> span)
        {
            var start = 0;
            while (start < span.Length && char.IsWhiteSpace(span[start]))
                start++;
            return span.Slice(start);
        }

        public static ReadOnlySpan<char> TrimEnd(this ReadOnlySpan<char> span)
        {
            var end = span.Length;
            while (end > 0 && char.IsWhiteSpace(span[end - 1]))
                end--;
            return span.Slice(0, end);
        }

        public static ReadOnlySpan<char> Trim(this ReadOnlySpan<char> span, char trimChar) => span.TrimStart(trimChar).TrimEnd(trimChar);

        public static ReadOnlySpan<char> TrimStart(this ReadOnlySpan<char> span, char trimChar)
        {
            var start = 0;
            while (start < span.Length && span[start] == trimChar)
                start++;
            return span.Slice(start);
        }

        public static ReadOnlySpan<char> TrimEnd(this ReadOnlySpan<char> span, char trimChar)
        {
            var end = span.Length;
            while (end > 0 && span[end - 1] == trimChar)
                end--;
            return span.Slice(0, end);
        }

        private static bool IgnoresCase(StringComparison comparisonType) =>
            comparisonType == StringComparison.OrdinalIgnoreCase || comparisonType == StringComparison.CurrentCultureIgnoreCase
            || comparisonType == StringComparison.InvariantCultureIgnoreCase;
    }
}
