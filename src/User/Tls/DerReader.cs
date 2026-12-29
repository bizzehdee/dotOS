#nullable enable

using System;

namespace DotKernel.Tls
{
    /// <summary>
    /// Reads DER (X.690 §8, §10) from the front (#93). Only the one encoding that DER allows is taken: another could mean something else to another reader, and
    /// the signature would cover both. After a false nothing it gave is of use.
    /// </summary>
    internal struct DerReader
    {
        public const byte Boolean = 0x01;
        public const byte Integer = 0x02;
        public const byte BitString = 0x03;
        public const byte OctetString = 0x04;
        public const byte Null = 0x05;
        public const byte ObjectIdentifier = 0x06;
        public const byte UtcTime = 0x17;
        public const byte GeneralizedTime = 0x18;
        public const byte Sequence = 0x30;
        public const byte Set = 0x31;

        /// <summary>Of a context-specific tag with other elements in it, and of one with a value.</summary>
        public const byte Constructed = 0xA0;
        public const byte Primitive = 0x80;

        private const int DaysTo1970 = 719468;              // from 0000-03-01

        private readonly byte[] _data;
        private readonly int _end;
        private int _at;

        public DerReader(byte[] data) : this(data, 0, data.Length)
        {
        }

        private DerReader(byte[] data, int at, int end)
        {
            _data = data;
            _at = at;
            _end = end;
        }

        public bool IsAtEnd => _at == _end;

        /// <summary>What is left.</summary>
        public ReadOnlySpan<byte> Bytes => new ReadOnlySpan<byte>(_data).Slice(_at, _end - _at);

        public bool IsNext(byte tag) => _at < _end && _data[_at] == tag;

        /// <summary>The next element, which must have this tag.</summary>
        public bool TryRead(byte tag, out DerReader contents) => TryRead(tag, out contents, out _);

        /// <param name="whole">The element with its tag and length.</param>
        public bool TryRead(byte tag, out DerReader contents, out DerReader whole)
        {
            if (IsNext(tag))
                return TryReadAny(out _, out contents, out whole);
            contents = whole = default;
            return false;
        }

        public bool TryReadAny(out byte tag, out DerReader contents, out DerReader whole)
        {
            tag = 0;
            contents = whole = default;
            if (_end - _at < 2)
                return false;
            var start = _at;
            tag = _data[start];
            if ((tag & 0x1F) == 0x1F)
                return false;                               // a tag of several bytes, which nothing here has
            int length = _data[start + 1];
            var from = start + 2;
            if (length >= 0x80)
            {
                var count = length & 0x7F;
                if (count is 0 or > 3 || _end - from < count)
                    return false;
                length = 0;
                for (var i = 0; i < count; i++)
                    length = (length << 8) | _data[from + i];
                from += count;
                if (length < 0x80 || length >> (8 * (count - 1)) == 0)
                    return false;                           // it would have been shorter
            }

            if (_end - from < length)
                return false;
            contents = new DerReader(_data, from, from + length);
            whole = new DerReader(_data, start, from + length);
            _at = from + length;
            return true;
        }

        /// <summary>A number that is not negative, without the zero that shows it.</summary>
        public bool TryReadNumber(out ReadOnlySpan<byte> number)
        {
            number = default;
            if (!TryRead(Integer, out var contents) || contents.IsAtEnd)
                return false;
            var bytes = contents.Bytes;
            if (bytes[0] >= 0x80 || (bytes.Length > 1 && bytes[0] == 0 && bytes[1] < 0x80))
                return false;
            number = bytes[0] == 0 ? bytes.Slice(1) : bytes;
            return true;
        }

        public bool TryReadSmallNumber(out int number)
        {
            number = 0;
            if (!TryReadNumber(out var bytes) || bytes.Length > 3)
                return false;
            foreach (var each in bytes)
                number = (number << 8) | each;
            return true;
        }

        public bool TryReadBoolean(out bool value)
        {
            value = false;
            if (!TryRead(Boolean, out var contents) || contents.Bytes.Length != 1 || contents.Bytes[0] is not (0 or 0xFF))
                return false;
            value = contents.Bytes[0] != 0;
            return true;
        }

        /// <summary>A string of bits, of which the last <paramref name="unused"/> are none.</summary>
        public bool TryReadBits(out DerReader bits, out int unused)
        {
            unused = 0;
            if (!TryRead(BitString, out bits) || bits.IsAtEnd)
                return false;
            unused = bits._data[bits._at++];
            return unused == 0 || (unused < 8 && !bits.IsAtEnd && (bits._data[bits._end - 1] & ((1 << unused) - 1)) == 0);
        }

        /// <summary>A UTCTime or GeneralizedTime as RFC 5280 §4.1.2.5 has them, in seconds since 1970.</summary>
        public bool TryReadTime(out long seconds)
        {
            seconds = 0;
            var isShort = IsNext(UtcTime);
            if (!TryRead(isShort ? UtcTime : GeneralizedTime, out var contents))
                return false;
            var text = contents.Bytes;
            var yearDigits = isShort ? 2 : 4;
            if (text.Length != yearDigits + 11 || text[text.Length - 1] != 'Z')
                return false;
            for (var i = 0; i < text.Length - 1; i++)
            {
                if (text[i] is < (byte)'0' or > (byte)'9')
                    return false;
            }

            var year = Digits(text, 0, yearDigits);
            if (isShort)
                year += year < 50 ? 2000 : 1900;
            var month = Digits(text, yearDigits, 2);
            var day = Digits(text, yearDigits + 2, 2);
            var hour = Digits(text, yearDigits + 4, 2);
            var minute = Digits(text, yearDigits + 6, 2);
            var second = Digits(text, yearDigits + 8, 2);
            if (month is 0 or > 12 || day == 0 || day > DaysIn(month, year) || hour > 23 || minute > 59 || second > 59)
                return false;
            seconds = (Days(year, month, day) * 86400) + (hour * 3600) + (minute * 60) + second;
            return true;
        }

        private static int Digits(ReadOnlySpan<byte> text, int at, int count)
        {
            var value = 0;
            for (var i = at; i < at + count; i++)
                value = (value * 10) + (text[i] - '0');
            return value;
        }

        private static int DaysIn(int month, int year) =>
            month == 2 ? (year % 4 == 0 && (year % 100 != 0 || year % 400 == 0) ? 29 : 28) : month is 4 or 6 or 9 or 11 ? 30 : 31;

        // Years begin in March, so that the day that some have comes last.
        private static long Days(int year, int month, int day)
        {
            if (month <= 2)
                year--;
            var dayOfYear = (((153 * (month > 2 ? month - 3 : month + 9)) + 2) / 5) + day - 1;
            return (365L * year) + (year / 4) - (year / 100) + (year / 400) + dayOfYear - DaysTo1970;
        }
    }
}
