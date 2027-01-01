using Internal.Runtime.CompilerHelpers;

namespace System.Text
{
    /// <summary>
    /// A growable buffer of characters (#44), the BCL's common members. Formatting is invariant: an argument that is
    /// <see cref="ISpanFormattable"/> formats itself, an <see cref="IFormattable"/> through its <c>ToString(format, null)</c>,
    /// anything else through <c>ToString()</c>.
    /// </summary>
    public sealed class StringBuilder
    {
        private const int DefaultCapacity = 16;
        private const int FormatBufferLength = 128;

        private char[] _chars;
        private int _length;

        public StringBuilder()
            : this(DefaultCapacity)
        {
        }

        public StringBuilder(int capacity)
        {
            _chars = new char[capacity > 0 ? capacity : DefaultCapacity];
        }

        public StringBuilder(string value)
            : this(value == null ? DefaultCapacity : value.Length + DefaultCapacity)
        {
            Append(value);
        }

        public int Capacity => _chars.Length;

        public int Length
        {
            get => _length;
            set
            {
                if (value < 0)
                    FailFast.Because(ExceptionKind.ArgumentOutOfRange, "StringBuilder.Length: negative");
                Reserve(value);
                for (var i = _length; i < value; i++)
                    _chars[i] = '\0';
                _length = value;
            }
        }

        public char this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_length)
                    FailFast.Because(ExceptionKind.IndexOutOfRange, "StringBuilder: index out of range");
                return _chars[index];
            }

            set
            {
                if ((uint)index >= (uint)_length)
                    FailFast.Because(ExceptionKind.IndexOutOfRange, "StringBuilder: index out of range");
                _chars[index] = value;
            }
        }

        public StringBuilder Append(char value)
        {
            Reserve(_length + 1);
            _chars[_length++] = value;
            return this;
        }

        public StringBuilder Append(char value, int repeatCount)
        {
            Reserve(_length + repeatCount);
            for (var i = 0; i < repeatCount; i++)
                _chars[_length++] = value;
            return this;
        }

        public StringBuilder Append(string value) => value == null ? this : Append(value.AsSpan());

        public StringBuilder Append(char[] value) => value == null ? this : Append(new ReadOnlySpan<char>(value));

        public StringBuilder Append(ReadOnlySpan<char> value)
        {
            Reserve(_length + value.Length);
            for (var i = 0; i < value.Length; i++)
                _chars[_length++] = value[i];
            return this;
        }

        public StringBuilder Append(bool value) => Append(value ? "True" : "False");

        public StringBuilder Append(sbyte value) => AppendSpanFormattable(value);

        public StringBuilder Append(byte value) => AppendSpanFormattable(value);

        public StringBuilder Append(short value) => AppendSpanFormattable(value);

        public StringBuilder Append(ushort value) => AppendSpanFormattable(value);

        public StringBuilder Append(int value) => AppendSpanFormattable(value);

        public StringBuilder Append(uint value) => AppendSpanFormattable(value);

        public StringBuilder Append(long value) => AppendSpanFormattable(value);

        public StringBuilder Append(ulong value) => AppendSpanFormattable(value);

        public StringBuilder Append(object value) => value == null ? this : AppendFormatted(value, default, 0);

        public StringBuilder Append(StringBuilder value) => value == null ? this : Append(new ReadOnlySpan<char>(value._chars).Slice(0, value._length));

        public StringBuilder AppendLine() => Append('\n');

        public StringBuilder AppendLine(string value) => Append(value).Append('\n');

        public StringBuilder Insert(int index, string value)
        {
            if ((uint)index > (uint)_length)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "StringBuilder.Insert: index out of range");
            if (value == null || value.Length == 0)
                return this;
            Reserve(_length + value.Length);
            for (var i = _length - 1; i >= index; i--)
                _chars[i + value.Length] = _chars[i];
            for (var i = 0; i < value.Length; i++)
                _chars[index + i] = value[i];
            _length += value.Length;
            return this;
        }

        public StringBuilder Insert(int index, char value) => Insert(index, new string(value, 1));

        public StringBuilder Remove(int startIndex, int length)
        {
            if (startIndex < 0 || length < 0 || startIndex > _length - length)
                FailFast.Because(ExceptionKind.ArgumentOutOfRange, "StringBuilder.Remove: out of range");
            for (var i = startIndex; i + length < _length; i++)
                _chars[i] = _chars[i + length];
            _length -= length;
            return this;
        }

        public StringBuilder Replace(char oldChar, char newChar)
        {
            for (var i = 0; i < _length; i++)
            {
                if (_chars[i] == oldChar)
                    _chars[i] = newChar;
            }

            return this;
        }

        public StringBuilder Clear()
        {
            _length = 0;
            return this;
        }

        public override string ToString() => new string(new ReadOnlySpan<char>(_chars).Slice(0, _length));

        public string ToString(int startIndex, int length)
        {
            if (startIndex < 0 || length < 0 || startIndex > _length - length)
                return FailFast.Because<string>(ExceptionKind.ArgumentOutOfRange, "StringBuilder.ToString: out of range");
            return new string(new ReadOnlySpan<char>(_chars).Slice(startIndex, length));
        }

        public StringBuilder AppendFormat(string format, object arg0) => AppendFormat(format, new[] { arg0 });

        public StringBuilder AppendFormat(string format, object arg0, object arg1) => AppendFormat(format, new[] { arg0, arg1 });

        public StringBuilder AppendFormat(string format, object arg0, object arg1, object arg2) => AppendFormat(format, new[] { arg0, arg1, arg2 });

        /// <summary>
        /// Composite formatting: <c>{index[,alignment][:format]}</c> holes, <c>{{</c> and <c>}}</c> for braces. A malformed
        /// format or an index past the arguments is an unhandled failure, as .NET's FormatException would be.
        /// </summary>
        public StringBuilder AppendFormat(string format, params object[] args)
        {
            if (format == null)
                return FailFast.Because<StringBuilder>(ExceptionKind.ArgumentNull, "string.Format: null format");
            var i = 0;
            while (i < format.Length)
            {
                var c = format[i++];
                if (c == '}')
                {
                    if (i < format.Length && format[i] == '}')
                    {
                        i++;
                        Append('}');
                        continue;
                    }

                    return FailFast.Because<StringBuilder>(ExceptionKind.Format, "string.Format: unmatched '}'");
                }

                if (c != '{')
                {
                    Append(c);
                    continue;
                }

                if (i < format.Length && format[i] == '{')
                {
                    i++;
                    Append('{');
                    continue;
                }

                if (!ReadNumber(format, ref i, out var index) || index >= args.Length)
                    return FailFast.Because<StringBuilder>(ExceptionKind.Format, "string.Format: bad argument index");
                var alignment = 0;
                if (i < format.Length && format[i] == ',')
                {
                    i++;
                    var negative = i < format.Length && format[i] == '-';
                    if (negative)
                        i++;
                    if (!ReadNumber(format, ref i, out alignment))
                        return FailFast.Because<StringBuilder>(ExceptionKind.Format, "string.Format: bad alignment");
                    if (negative)
                        alignment = -alignment;
                }

                var formatStart = i;
                var formatLength = 0;
                if (i < format.Length && format[i] == ':')
                {
                    formatStart = ++i;
                    while (i < format.Length && format[i] != '}')
                        i++;
                    formatLength = i - formatStart;
                }

                if (i >= format.Length || format[i] != '}')
                    return FailFast.Because<StringBuilder>(ExceptionKind.Format, "string.Format: unclosed hole");
                i++;
                AppendFormatted(args[index], format.AsSpan(formatStart, formatLength), alignment);
            }

            return this;
        }

        /// <summary>One formatted value, padded to |<paramref name="alignment"/>| characters (left-aligned when negative).</summary>
        internal StringBuilder AppendFormatted(object value, ReadOnlySpan<char> format, int alignment)
        {
            var start = _length;
            if (value is ISpanFormattable spanFormattable)
            {
                Span<char> buffer = stackalloc char[FormatBufferLength];
                if (spanFormattable.TryFormat(buffer, out var written, format, null))
                    Append(buffer.Slice(0, written));
                else
                    Append(spanFormattable.ToString(format.Length == 0 ? null : new string(format), null));
            }
            else if (value is IFormattable formattable)
            {
                Append(formattable.ToString(format.Length == 0 ? null : new string(format), null));
            }
            else if (value != null)
            {
                Append(value.ToString());
            }

            Pad(start, alignment);
            return this;
        }

        internal StringBuilder AppendPadded(ReadOnlySpan<char> value, int alignment)
        {
            var start = _length;
            Append(value);
            Pad(start, alignment);
            return this;
        }

        private StringBuilder AppendSpanFormattable<T>(T value) where T : ISpanFormattable
        {
            Span<char> buffer = stackalloc char[FormatBufferLength];
            value.TryFormat(buffer, out var written, default, null);
            return Append(buffer.Slice(0, written));
        }

        // Pads what was appended since `start` to the alignment's width: spaces before it when positive, after when negative.
        private void Pad(int start, int alignment)
        {
            var width = alignment < 0 ? -alignment : alignment;
            var written = _length - start;
            if (written >= width)
                return;
            var padding = width - written;
            if (alignment < 0)
            {
                Append(' ', padding);
                return;
            }

            Reserve(_length + padding);
            for (var i = _length - 1; i >= start; i--)
                _chars[i + padding] = _chars[i];
            for (var i = 0; i < padding; i++)
                _chars[start + i] = ' ';
            _length += padding;
        }

        private static bool ReadNumber(string text, ref int i, out int value)
        {
            value = 0;
            var start = i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9' && value < 1_000_000)
                value = value * 10 + (text[i++] - '0');
            return i > start;
        }

        private void Reserve(int needed)
        {
            if (needed <= _chars.Length)
                return;
            var capacity = _chars.Length * 2;
            if (capacity < needed)
                capacity = needed;
            var bigger = new char[capacity];
            for (var i = 0; i < _length; i++)
                bigger[i] = _chars[i];
            _chars = bigger;
        }
    }
}
