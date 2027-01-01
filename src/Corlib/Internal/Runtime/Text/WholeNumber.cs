using System;

namespace Internal.Runtime.Text
{
    /// <summary>
    /// A whole number of fixed size (#121), for the exact arithmetic behind <see cref="FloatFormatting"/> and <see cref="FloatParsing"/>: 32-bit words in memory
    /// of the caller's, the lowest first. Nothing is checked for room: the callers know how large their numbers get.
    /// </summary>
    internal ref struct WholeNumber
    {
        private readonly Span<uint> _words;
        private int _length;            // words in use; the highest is not 0

        public WholeNumber(Span<uint> words, ulong value)
        {
            _words = words;
            _words[0] = (uint)value;
            _words[1] = (uint)(value >> 32);
            _length = _words[1] != 0 ? 2 : _words[0] != 0 ? 1 : 0;
        }

        public bool IsZero => _length == 0;

        public int BitLength
        {
            get
            {
                if (_length == 0)
                    return 0;
                var bits = (_length - 1) * 32;
                for (var top = _words[_length - 1]; top != 0; top >>= 1)
                    bits++;
                return bits;
            }
        }

        /// <summary>This times <paramref name="factor"/>, plus <paramref name="added"/>.</summary>
        public void Multiply(uint factor, uint added = 0)
        {
            ulong carry = added;
            for (var i = 0; i < _length; i++)
            {
                carry += (ulong)_words[i] * factor;
                _words[i] = (uint)carry;
                carry >>= 32;
            }

            if (carry != 0)
                _words[_length++] = (uint)carry;
        }

        public void MultiplyByPowerOfTen(int exponent)
        {
            for (; exponent >= 9; exponent -= 9)
                Multiply(1_000_000_000);
            uint rest = 1;
            for (; exponent > 0; exponent--)
                rest *= 10;
            if (rest != 1)
                Multiply(rest);
        }

        public void ShiftLeft(int bits)
        {
            if (_length == 0 || bits == 0)
                return;
            var words = bits / 32;
            bits %= 32;
            var above = bits == 0 ? 0 : _words[_length - 1] >> (32 - bits);
            for (var i = _length - 1; i >= 0; i--)
            {
                var below = bits == 0 || i == 0 ? 0 : _words[i - 1] >> (32 - bits);
                _words[i + words] = _words[i] << bits | below;
            }

            for (var i = 0; i < words; i++)
                _words[i] = 0;
            _length += words;
            if (above != 0)
                _words[_length++] = above;
        }

        /// <summary>Less than 0, 0 or more than 0, as this is less than, equal to or more than <paramref name="other"/>.</summary>
        public readonly int CompareTo(in WholeNumber other)
        {
            if (_length != other._length)
                return _length - other._length;
            for (var i = _length - 1; i >= 0; i--)
            {
                if (_words[i] != other._words[i])
                    return _words[i] < other._words[i] ? -1 : 1;
            }

            return 0;
        }

        /// <summary>As <see cref="CompareTo"/>, for the sum of this and <paramref name="added"/>.</summary>
        public readonly int CompareSum(in WholeNumber added, in WholeNumber other)
        {
            // From the top down: `over` is how much the words of `other` so far are ahead of the sum's.
            long over = 0;
            var longest = _length > added._length ? _length : added._length;
            for (var i = (longest > other._length ? longest : other._length) - 1; i >= 0; i--)
            {
                over = (over << 32) + other.Word(i) - Word(i) - added.Word(i);
                if (over < 0)
                    return 1;
                if (over > 2)
                    return -1;
            }

            return over > 0 ? -1 : 0;
        }

        /// <summary>Takes away <paramref name="other"/>, which is not more than this.</summary>
        public void Subtract(in WholeNumber other)
        {
            long borrow = 0;
            for (var i = 0; i < _length; i++)
            {
                borrow += (long)_words[i] - other.Word(i);
                _words[i] = (uint)borrow;
                borrow >>= 32;
            }

            while (_length > 0 && _words[_length - 1] == 0)
                _length--;
        }

        /// <summary>Divides by <paramref name="divisor"/>, leaving the remainder here; the quotient is known to be less than 10.</summary>
        public int DivideToDigit(in WholeNumber divisor)
        {
            var digit = 0;
            while (CompareTo(divisor) >= 0)
            {
                Subtract(divisor);
                digit++;
            }

            return digit;
        }

        private readonly uint Word(int index) => index < _length ? _words[index] : 0;
    }
}
