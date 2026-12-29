#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// The tag of ChaCha20-Poly1305 (RFC 8439 §2.5): a polynomial over the message modulo 2^130 - 5, in five limbs of 26 bits. A key is for one message.
    /// </summary>
    internal sealed class Poly1305
    {
        public const int BlockBytes = 16;

        private const uint Mask = 0x3FFFFFF;
        private const ulong TopBit = 1 << 24;               // 2^128, behind each block

        private readonly ulong _r0, _r1, _r2, _r3, _r4;
        private readonly ulong _s0, _s1;
        private readonly byte[] _last = new byte[BlockBytes];
        private ulong _h0, _h1, _h2, _h3, _h4;

        /// <param name="key">32 bytes: r, of which some bits are cleared, and s.</param>
        public Poly1305(ReadOnlySpan<byte> key)
        {
            var low = LittleEndian.Read64(key) & 0x0FFFFFFC0FFFFFFF;
            var high = LittleEndian.Read64(key.Slice(8)) & 0x0FFFFFFC0FFFFFFC;
            _r0 = low & Mask;
            _r1 = (low >> 26) & Mask;
            _r2 = ((low >> 52) | (high << 12)) & Mask;
            _r3 = (high >> 14) & Mask;
            _r4 = high >> 40;
            _s0 = LittleEndian.Read64(key.Slice(16));
            _s1 = LittleEndian.Read64(key.Slice(24));
        }

        /// <summary>The data, with zeros up to the next block.</summary>
        public void AppendPadded(ReadOnlySpan<byte> data)
        {
            var at = 0;
            for (; at + BlockBytes <= data.Length; at += BlockBytes)
                AppendBlock(data.Slice(at));
            if (at == data.Length)
                return;
            Array.Clear(_last, 0, BlockBytes);
            data.Slice(at).CopyTo(_last);
            AppendBlock(_last);
        }

        public void Finish(Span<byte> tag)
        {
            Carry();
            Carry();
            // h - p, which is taken when it is not negative; without asking which.
            var g0 = _h0 + 5;
            var g1 = _h1 + (g0 >> 26);
            var g2 = _h2 + (g1 >> 26);
            var g3 = _h3 + (g2 >> 26);
            var g4 = _h4 + (g3 >> 26) - (1UL << 26);
            var keep = 0UL - (g4 >> 63);                    // all ones when it is negative
            var h0 = (_h0 & keep) | (g0 & Mask & ~keep);
            var h1 = (_h1 & keep) | (g1 & Mask & ~keep);
            var h2 = (_h2 & keep) | (g2 & Mask & ~keep);
            var h3 = (_h3 & keep) | (g3 & Mask & ~keep);
            var h4 = (_h4 & keep) | (g4 & Mask & ~keep);

            var low = h0 | (h1 << 26) | (h2 << 52);
            var high = (h2 >> 12) | (h3 << 14) | (h4 << 40);
            var sum = low + _s0;
            var carry = ((low & _s0) | ((low | _s0) & ~sum)) >> 63;
            LittleEndian.Write64(tag, sum);
            LittleEndian.Write64(tag.Slice(8), high + _s1 + carry);
        }

        private void AppendBlock(ReadOnlySpan<byte> block)
        {
            var low = LittleEndian.Read64(block);
            var high = LittleEndian.Read64(block.Slice(8));
            var h0 = _h0 + (low & Mask);
            var h1 = _h1 + ((low >> 26) & Mask);
            var h2 = _h2 + (((low >> 52) | (high << 12)) & Mask);
            var h3 = _h3 + ((high >> 14) & Mask);
            var h4 = _h4 + ((high >> 40) | TopBit);

            // What goes past 2^130 comes back times 5.
            var f1 = _r1 * 5;
            var f2 = _r2 * 5;
            var f3 = _r3 * 5;
            var f4 = _r4 * 5;
            _h0 = (h0 * _r0) + (h1 * f4) + (h2 * f3) + (h3 * f2) + (h4 * f1);
            _h1 = (h0 * _r1) + (h1 * _r0) + (h2 * f4) + (h3 * f3) + (h4 * f2);
            _h2 = (h0 * _r2) + (h1 * _r1) + (h2 * _r0) + (h3 * f4) + (h4 * f3);
            _h3 = (h0 * _r3) + (h1 * _r2) + (h2 * _r1) + (h3 * _r0) + (h4 * f4);
            _h4 = (h0 * _r4) + (h1 * _r3) + (h2 * _r2) + (h3 * _r1) + (h4 * _r0);
            Carry();
        }

        private void Carry()
        {
            _h1 += _h0 >> 26;
            _h0 &= Mask;
            _h2 += _h1 >> 26;
            _h1 &= Mask;
            _h3 += _h2 >> 26;
            _h2 &= Mask;
            _h4 += _h3 >> 26;
            _h3 &= Mask;
            _h0 += (_h4 >> 26) * 5;
            _h4 &= Mask;
            _h1 += _h0 >> 26;
            _h0 &= Mask;
        }
    }
}
