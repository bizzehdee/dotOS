#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// The hash of GCM (NIST SP 800-38D §6): a polynomial over GF(2^128). Tables would be faster, but are read at places that depend on the key. The products
    /// without carries are made of ordinary ones, whose digits are so far apart that no carry reaches the next.
    /// </summary>
    internal sealed class Ghash
    {
        private const int BlockBytes = 16;

        private readonly byte[] _last = new byte[BlockBytes];
        private ulong _keyHigh;                             // the first byte is in the highest bits
        private ulong _keyLow;
        private ulong _high;
        private ulong _low;

        public Ghash(ReadOnlySpan<byte> key)
        {
            _keyHigh = Read(key);
            _keyLow = Read(key.Slice(8));
        }

        public void Clear() => _keyHigh = _keyLow = _high = _low = 0;

        public void Start() => _high = _low = 0;

        /// <summary>The data, with zeros up to the next block.</summary>
        public void AppendPadded(ReadOnlySpan<byte> data)
        {
            var at = 0;
            for (; at + BlockBytes <= data.Length; at += BlockBytes)
                Append(Read(data.Slice(at)), Read(data.Slice(at + 8)));
            if (at == data.Length)
                return;
            Array.Clear(_last, 0, BlockBytes);
            data.Slice(at).CopyTo(_last);
            Append(Read(_last), Read(_last.AsSpan(8)));
        }

        public void Finish(ulong associatedBits, ulong textBits, Span<byte> tag)
        {
            Append(associatedBits, textBits);
            LittleEndian.Write64(tag, Swap(_high));
            LittleEndian.Write64(tag.Slice(8), Swap(_low));
        }

        // GCM counts bits from the highest, so that the product of two is one place too low (its 255 bits begin at the second).
        private void Append(ulong high, ulong low)
        {
            high ^= _high;
            low ^= _low;
            Multiply(high, _keyHigh, out var h1, out var h0);
            Multiply(low, _keyLow, out var l1, out var l0);
            Multiply(high ^ low, _keyHigh ^ _keyLow, out var m1, out var m0);
            m1 ^= h1 ^ l1;
            m0 ^= h0 ^ l0;
            var x3 = h1;
            var x2 = h0 ^ m1;
            var x1 = l1 ^ m0;
            var x0 = l0;
            x3 = (x3 << 1) | (x2 >> 63);
            x2 = (x2 << 1) | (x1 >> 63);
            x1 = (x1 << 1) | (x0 >> 63);
            x0 <<= 1;

            // Modulo x^128 + x^7 + x^2 + x + 1, where a higher power is a lower bit: the two low words go up.
            x1 ^= (x0 << 63) ^ (x0 << 62) ^ (x0 << 57);
            x2 ^= x0 ^ (x0 >> 1) ^ (x0 >> 2) ^ (x0 >> 7);
            x2 ^= (x1 << 63) ^ (x1 << 62) ^ (x1 << 57);
            x3 ^= x1 ^ (x1 >> 1) ^ (x1 >> 2) ^ (x1 >> 7);
            _high = x3;
            _low = x2;
        }

        private static void Multiply(ulong a, ulong b, out ulong high, out ulong low)
        {
            low = MultiplyLow(a, b);
            // The other half is the low one of the two read backwards, one place further.
            high = Reverse(MultiplyLow(Reverse(a), Reverse(b))) >> 1;
        }

        // Every fourth bit is a digit: at most 16 of them meet, and only the last could carry, out of the word.
        private static ulong MultiplyLow(ulong a, ulong b)
        {
            const ulong digits = 0x1111_1111_1111_1111;
            var a0 = a & digits;
            var a1 = a & (digits << 1);
            var a2 = a & (digits << 2);
            var a3 = a & (digits << 3);
            var b0 = b & digits;
            var b1 = b & (digits << 1);
            var b2 = b & (digits << 2);
            var b3 = b & (digits << 3);
            var c0 = (a0 * b0) ^ (a1 * b3) ^ (a2 * b2) ^ (a3 * b1);
            var c1 = (a0 * b1) ^ (a1 * b0) ^ (a2 * b3) ^ (a3 * b2);
            var c2 = (a0 * b2) ^ (a1 * b1) ^ (a2 * b0) ^ (a3 * b3);
            var c3 = (a0 * b3) ^ (a1 * b2) ^ (a2 * b1) ^ (a3 * b0);
            return (c0 & digits) | (c1 & (digits << 1)) | (c2 & (digits << 2)) | (c3 & (digits << 3));
        }

        private static ulong Reverse(ulong x)
        {
            x = ((x >> 1) & 0x5555_5555_5555_5555) | ((x & 0x5555_5555_5555_5555) << 1);
            x = ((x >> 2) & 0x3333_3333_3333_3333) | ((x & 0x3333_3333_3333_3333) << 2);
            x = ((x >> 4) & 0x0F0F_0F0F_0F0F_0F0F) | ((x & 0x0F0F_0F0F_0F0F_0F0F) << 4);
            return Swap(x);
        }

        private static ulong Swap(ulong x)
        {
            x = ((x >> 8) & 0x00FF_00FF_00FF_00FF) | ((x & 0x00FF_00FF_00FF_00FF) << 8);
            x = ((x >> 16) & 0x0000_FFFF_0000_FFFF) | ((x & 0x0000_FFFF_0000_FFFF) << 16);
            return (x >> 32) | (x << 32);
        }

        private static ulong Read(ReadOnlySpan<byte> from) => Swap(LittleEndian.Read64(from));
    }
}
