using System.Runtime;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using DotKernel.Core.Boot;
using Internal.Runtime.CompilerHelpers;

namespace System
{
    /// <summary>
    /// UTF-16 text (#44): the BCL's ordinal members, invariant culture only. Comparisons that name a culture act as the
    /// ordinal ones. The hash is SipHash-2-4 keyed per process by the user runtime (<c>dk_string_hash_key</c>), so keys
    /// cannot be crafted to collide. The kernel uses only the length and the indexer.
    /// </summary>
    public sealed class String : IEquatable<string>, IComparable<string>
    {
        // Field names, types and order are the runtime's string layout; ILC emits string literals with it.
#pragma warning disable CS0649
        private readonly int _stringLength;
        private char _firstChar;
#pragma warning restore CS0649

        public static readonly string Empty = "";

        private static ulong s_hashKey0;
        private static ulong s_hashKey1;
        private static int s_hashKeyReady;

        // ILC compiles `new string(...)` to a call to the static Ctor with the same parameters; the instance constructor
        // itself is never called. The kernel and the user runtime allocate it (Kernel/Core/Rt/Strings.cs).
        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern String(char c, int count);

        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern String(char[] value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern String(char[] value, int startIndex, int length);

        [MethodImpl(MethodImplOptions.InternalCall)]
#if SAFE_SURFACE
        internal extern unsafe String(char* value, int startIndex, int length);
#else
        public extern unsafe String(char* value, int startIndex, int length);
#endif

        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern String(ReadOnlySpan<char> value);

        // ILC calls Ctor as an ordinary method, so it needs a body: an extern here is left undefined.
        private static string Ctor(char c, int count) => NewString(c, count);

        private static string Ctor(char[] value) => value == null ? "" : Ctor(new ReadOnlySpan<char>(value));

        private static string Ctor(char[] value, int startIndex, int length) =>
            Ctor(new ReadOnlySpan<char>(value).Slice(startIndex, length));

        private static unsafe string Ctor(char* value, int startIndex, int length) => Ctor(new ReadOnlySpan<char>(value + startIndex, length));

        private static unsafe string Ctor(ReadOnlySpan<char> value)
        {
            if (value.Length == 0)
                return "";
            var result = NewString('\0', value.Length);
            fixed (char* characters = result)
            {
                for (var i = 0; i < value.Length; i++)
                    characters[i] = value[i];
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkNewString")]
        private static extern string NewString(char c, int count);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_string_hash_key")]
        private static extern unsafe void HashKey(ulong* key);

        public int Length => _stringLength;

        public char this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_stringLength)
                    ThrowHelpers.ThrowIndexOutOfRangeException();
                return Unsafe.Add(ref _firstChar, index);
            }
        }

        public ref readonly char GetPinnableReference() => ref _firstChar;

        public static implicit operator ReadOnlySpan<char>(string value) => value.AsSpan();

        public static bool operator ==(string a, string b) => Equals(a, b);

        public static bool operator !=(string a, string b) => !Equals(a, b);

        public static bool IsNullOrEmpty(string value) => value == null || value._stringLength == 0;

        public static bool IsNullOrWhiteSpace(string value)
        {
            if (value == null)
                return true;
            for (var i = 0; i < value.Length; i++)
            {
                if (!char.IsWhiteSpace(value[i]))
                    return false;
            }

            return true;
        }

        public static bool Equals(string a, string b)
        {
            if ((object)a == b)
                return true;
            if ((object)a == null || (object)b == null)
                return false;
            return a.AsSpan().SequenceEqual(b.AsSpan());
        }

        public static bool Equals(string a, string b, StringComparison comparisonType) =>
            ((object)a == null || (object)b == null) ? (object)a == b : a.AsSpan().Equals(b.AsSpan(), comparisonType);

        public bool Equals(string value) => Equals(this, value);

        public bool Equals(string value, StringComparison comparisonType) => Equals(this, value, comparisonType);

        public override bool Equals(object obj) => obj is string other && Equals(this, other);

        public override unsafe int GetHashCode()
        {
            if (Volatile.Read(ref s_hashKeyReady) == 0)
            {
                var key = stackalloc ulong[2];
                HashKey(key);
                s_hashKey0 = key[0];
                s_hashKey1 = key[1];
                Volatile.Write(ref s_hashKeyReady, 1);
            }

            var hash = new SipHash24(s_hashKey0, s_hashKey1);
            for (var i = 0; i < _stringLength; i++)
            {
                var c = this[i];
                hash.AppendByte((byte)c);
                hash.AppendByte((byte)(c >> 8));
            }

            var value = hash.Finish();
            return (int)value ^ (int)(value >> 32);
        }

        public static int CompareOrdinal(string strA, string strB)
        {
            if ((object)strA == strB)
                return 0;
            if ((object)strA == null)
                return -1;
            if ((object)strB == null)
                return 1;
            return strA.AsSpan().SequenceCompareTo(strB.AsSpan());
        }

        public static int Compare(string strA, string strB, StringComparison comparisonType)
        {
            if ((object)strA == strB)
                return 0;
            if ((object)strA == null)
                return -1;
            if ((object)strB == null)
                return 1;
            return strA.AsSpan().CompareTo(strB.AsSpan(), comparisonType);
        }

        public int CompareTo(string strB) => CompareOrdinal(this, strB);

        public override string ToString() => this;

        public char[] ToCharArray()
        {
            var array = new char[_stringLength];
            this.AsSpan().CopyTo(array);
            return array;
        }

        public void CopyTo(Span<char> destination) => this.AsSpan().CopyTo(destination);

        public string Substring(int startIndex) => Substring(startIndex, _stringLength - startIndex);

        public string Substring(int startIndex, int length)
        {
            if ((uint)startIndex > (uint)_stringLength || (uint)length > (uint)(_stringLength - startIndex))
                return FailFast.Because<string>(ExceptionKind.ArgumentOutOfRange, "string.Substring: out of range");
            if (startIndex == 0 && length == _stringLength)
                return this;
            return new string(this.AsSpan().Slice(startIndex, length));
        }

        public int IndexOf(char value) => this.AsSpan().IndexOf(value);

        public int IndexOf(char value, int startIndex)
        {
            if ((uint)startIndex > (uint)_stringLength)
                return FailFast.Because<int>(ExceptionKind.ArgumentOutOfRange, "string.IndexOf: start out of range");
            var found = this.AsSpan().Slice(startIndex).IndexOf(value);
            return found < 0 ? -1 : found + startIndex;
        }

        public int IndexOf(string value) => IndexOf(value, StringComparison.Ordinal);

        public int IndexOf(string value, StringComparison comparisonType) => this.AsSpan().IndexOf(value.AsSpan(), comparisonType);

        public int IndexOf(string value, int startIndex)
        {
            if ((uint)startIndex > (uint)_stringLength)
                return FailFast.Because<int>(ExceptionKind.ArgumentOutOfRange, "string.IndexOf: start out of range");
            var found = this.AsSpan().Slice(startIndex).IndexOf(value.AsSpan());
            return found < 0 ? -1 : found + startIndex;
        }

        public int LastIndexOf(char value) => this.AsSpan().LastIndexOf(value);

        public int LastIndexOf(string value) => this.AsSpan().LastIndexOf(value.AsSpan());

        public bool Contains(char value) => IndexOf(value) >= 0;

        public bool Contains(string value) => IndexOf(value) >= 0;

        public bool StartsWith(char value) => _stringLength > 0 && this[0] == value;

        public bool StartsWith(string value) => this.AsSpan().StartsWith(value.AsSpan());

        public bool StartsWith(string value, StringComparison comparisonType) => this.AsSpan().StartsWith(value.AsSpan(), comparisonType);

        public bool EndsWith(char value) => _stringLength > 0 && this[_stringLength - 1] == value;

        public bool EndsWith(string value) => this.AsSpan().EndsWith(value.AsSpan());

        public bool EndsWith(string value, StringComparison comparisonType) => this.AsSpan().EndsWith(value.AsSpan(), comparisonType);

        public string Trim() => Of(this.AsSpan().Trim());

        public string Trim(char trimChar) => Of(this.AsSpan().Trim(trimChar));

        public string TrimStart() => Of(this.AsSpan().TrimStart());

        public string TrimStart(char trimChar) => Of(this.AsSpan().TrimStart(trimChar));

        public string TrimEnd() => Of(this.AsSpan().TrimEnd());

        public string TrimEnd(char trimChar) => Of(this.AsSpan().TrimEnd(trimChar));

        public string PadLeft(int totalWidth, char paddingChar = ' ')
        {
            if (totalWidth <= _stringLength)
                return this;
            var builder = new StringBuilder(totalWidth);
            builder.Append(paddingChar, totalWidth - _stringLength);
            builder.Append(this);
            return builder.ToString();
        }

        public string PadRight(int totalWidth, char paddingChar = ' ')
        {
            if (totalWidth <= _stringLength)
                return this;
            var builder = new StringBuilder(totalWidth);
            builder.Append(this);
            builder.Append(paddingChar, totalWidth - _stringLength);
            return builder.ToString();
        }

        public unsafe string Replace(char oldChar, char newChar)
        {
            var first = IndexOf(oldChar);
            if (first < 0)
                return this;
            var result = new string(this.AsSpan());
            fixed (char* characters = result)
            {
                for (var i = first; i < _stringLength; i++)
                {
                    if (characters[i] == oldChar)
                        characters[i] = newChar;
                }
            }

            return result;
        }

        public string Replace(string oldValue, string newValue)
        {
            if (IsNullOrEmpty(oldValue))
                return FailFast.Because<string>(ExceptionKind.Argument, "string.Replace: empty old value");
            var first = IndexOf(oldValue);
            if (first < 0)
                return this;
            var builder = new StringBuilder(_stringLength);
            var at = 0;
            while (first >= 0)
            {
                builder.Append(this.AsSpan().Slice(at, first - at));
                builder.Append(newValue);
                at = first + oldValue.Length;
                first = IndexOf(oldValue, at);
            }

            builder.Append(this.AsSpan().Slice(at));
            return builder.ToString();
        }

        public string[] Split(char separator)
        {
            var count = 1;
            for (var i = 0; i < _stringLength; i++)
            {
                if (this[i] == separator)
                    count++;
            }

            var parts = new string[count];
            var start = 0;
            var part = 0;
            for (var i = 0; i <= _stringLength; i++)
            {
                if (i == _stringLength || this[i] == separator)
                {
                    parts[part++] = Substring(start, i - start);
                    start = i + 1;
                }
            }

            return parts;
        }

        public unsafe string ToUpperInvariant()
        {
            var result = new string(this.AsSpan());
            fixed (char* characters = result)
            {
                for (var i = 0; i < _stringLength; i++)
                    characters[i] = char.ToUpperInvariant(characters[i]);
            }

            return result;
        }

        public unsafe string ToLowerInvariant()
        {
            var result = new string(this.AsSpan());
            fixed (char* characters = result)
            {
                for (var i = 0; i < _stringLength; i++)
                    characters[i] = char.ToLowerInvariant(characters[i]);
            }

            return result;
        }

        public static string Concat(string str0, string str1) => Concat(str0.AsSpan(), str1.AsSpan());

        public static string Concat(string str0, string str1, string str2) => Concat(str0.AsSpan(), str1.AsSpan(), str2.AsSpan());

        public static string Concat(string str0, string str1, string str2, string str3)
        {
            var builder = new StringBuilder();
            builder.Append(str0).Append(str1).Append(str2).Append(str3);
            return builder.ToString();
        }

        public static string Concat(params string[] values)
        {
            if (values == null)
                FailFast.Because(ExceptionKind.ArgumentNull, "string.Concat: null array");
            var builder = new StringBuilder();
            for (var i = 0; i < values.Length; i++)
                builder.Append(values[i]);
            return builder.ToString();
        }

        public static string Concat(object arg0, object arg1) => Concat(arg0?.ToString(), arg1?.ToString());

        public static string Concat(object arg0, object arg1, object arg2) => Concat(arg0?.ToString(), arg1?.ToString(), arg2?.ToString());

        public static string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1)
        {
            var builder = new StringBuilder(str0.Length + str1.Length);
            builder.Append(str0).Append(str1);
            return builder.ToString();
        }

        public static string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1, ReadOnlySpan<char> str2)
        {
            var builder = new StringBuilder(str0.Length + str1.Length + str2.Length);
            builder.Append(str0).Append(str1).Append(str2);
            return builder.ToString();
        }

        public static string Join(string separator, params string[] value)
        {
            if (value == null)
                FailFast.Because(ExceptionKind.ArgumentNull, "string.Join: null array");
            var builder = new StringBuilder();
            for (var i = 0; i < value.Length; i++)
            {
                if (i > 0)
                    builder.Append(separator);
                builder.Append(value[i]);
            }

            return builder.ToString();
        }

        public static string Join(char separator, params string[] value)
        {
            if (value == null)
                FailFast.Because(ExceptionKind.ArgumentNull, "string.Join: null array");
            var builder = new StringBuilder();
            for (var i = 0; i < value.Length; i++)
            {
                if (i > 0)
                    builder.Append(separator);
                builder.Append(value[i]);
            }

            return builder.ToString();
        }

        public static string Format(string format, object arg0) => new StringBuilder().AppendFormat(format, arg0).ToString();

        public static string Format(string format, object arg0, object arg1) => new StringBuilder().AppendFormat(format, arg0, arg1).ToString();

        public static string Format(string format, object arg0, object arg1, object arg2) =>
            new StringBuilder().AppendFormat(format, arg0, arg1, arg2).ToString();

        public static string Format(string format, params object[] args) => new StringBuilder().AppendFormat(format, args).ToString();

        private string Of(ReadOnlySpan<char> part) => part.Length == _stringLength ? this : new string(part);
    }
}
