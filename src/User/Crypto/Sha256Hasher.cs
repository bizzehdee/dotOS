#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// SHA-256 (FIPS 180-4, section 6.2) of data that comes in parts of any size.
    /// What it does depends on how much data there is, and not on what is in it.
    /// </summary>
    public sealed class Sha256Hasher : IHasher
    {
        private const int BlockSize = 64;
        private const int WordBytes = 4;
        private const int LengthBytes = 8;

        // The first 32 bits of the fractional parts of the cube roots of the first 64 primes (section 4.2.2).
        private static readonly uint[] K =
        {
            0x428A2F98, 0x71374491, 0xB5C0FBCF, 0xE9B5DBA5, 0x3956C25B, 0x59F111F1, 0x923F82A4, 0xAB1C5ED5,
            0xD807AA98, 0x12835B01, 0x243185BE, 0x550C7DC3, 0x72BE5D74, 0x80DEB1FE, 0x9BDC06A7, 0xC19BF174,
            0xE49B69C1, 0xEFBE4786, 0x0FC19DC6, 0x240CA1CC, 0x2DE92C6F, 0x4A7484AA, 0x5CB0A9DC, 0x76F988DA,
            0x983E5152, 0xA831C66D, 0xB00327C8, 0xBF597FC7, 0xC6E00BF3, 0xD5A79147, 0x06CA6351, 0x14292967,
            0x27B70A85, 0x2E1B2138, 0x4D2C6DFC, 0x53380D13, 0x650A7354, 0x766A0ABB, 0x81C2C92E, 0x92722C85,
            0xA2BFE8A1, 0xA81A664B, 0xC24B8B70, 0xC76C51A3, 0xD192E819, 0xD6990624, 0xF40E3585, 0x106AA070,
            0x19A4C116, 0x1E376C08, 0x2748774C, 0x34B0BCB5, 0x391C0CB3, 0x4ED8AA4A, 0x5B9CCA4F, 0x682E6FF3,
            0x748F82EE, 0x78A5636F, 0x84C87814, 0x8CC70208, 0x90BEFFFA, 0xA4506CEB, 0xBEF9A3F7, 0xC67178F2,
        };

        // The first 32 bits of the fractional parts of the square roots of the first 8 primes (section 5.3.3).
        private static readonly uint[] Initial =
        {
            0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
        };

        private readonly uint[] _state = new uint[8];
        private readonly uint[] _schedule = new uint[64];
        private readonly byte[] _block = new byte[BlockSize];
        private int _filled;
        private ulong _bytes;

        public Sha256Hasher() => Start();

        /// <summary>How long the hash is.</summary>
        public int HashBytes => Sha256.HashBytes;

        int IHasher.BlockBytes => BlockSize;

        int IHasher.HashBytes => HashBytes;

        public void Append(ReadOnlySpan<byte> data)
        {
            _bytes += (ulong)data.Length;
            while (data.Length != 0)
            {
                if (_filled == 0 && data.Length >= BlockSize)
                {
                    Compress(_state, _schedule, data.Slice(0, BlockSize));
                    data = data.Slice(BlockSize);
                    continue;
                }

                var part = data.Length < BlockSize - _filled ? data.Length : BlockSize - _filled;
                data.Slice(0, part).CopyTo(new Span<byte>(_block).Slice(_filled));
                data = data.Slice(part);
                _filled += part;
                if (_filled == BlockSize)
                    CompressBlock();
            }
        }

        /// <summary>The hash of all that was appended. Nothing of that is kept: the next <see cref="Append"/> starts another hash.</summary>
        public byte[] Finish()
        {
            // A 1 bit, zeros, and the length in bits, big-endian, at the end of a block.
            _block[_filled++] = 0x80;
            if (_filled > BlockSize - LengthBytes)
            {
                Array.Clear(_block, _filled, BlockSize - _filled);
                CompressBlock();
            }

            Array.Clear(_block, _filled, BlockSize - _filled);
            for (var i = 0; i < 8; i++)
                _block[BlockSize - 1 - i] = (byte)((_bytes << 3) >> (8 * i));
            CompressBlock();

            var hash = new byte[HashBytes];
            for (var i = 0; i < hash.Length; i++)
                hash[i] = (byte)(_state[i / WordBytes] >> (8 * (WordBytes - 1 - i % WordBytes)));
            Start();
            return hash;
        }

        private void Start()
        {
            for (var i = 0; i < 8; i++)
                _state[i] = Initial[i];
            Array.Clear(_schedule, 0, _schedule.Length);
            Array.Clear(_block, 0, BlockSize);
            _filled = 0;
            _bytes = 0;
        }

        private void CompressBlock()
        {
            Compress(_state, _schedule, _block);
            _filled = 0;
        }

        private static void Compress(uint[] h, uint[] w, ReadOnlySpan<byte> block)
        {
            for (var t = 0; t < 16; t++)
                w[t] = (uint)block[4 * t] << 24 | (uint)block[4 * t + 1] << 16 | (uint)block[4 * t + 2] << 8 | block[4 * t + 3];
            for (var t = 16; t < 64; t++)
            {
                var s0 = Rotate(w[t - 15], 7) ^ Rotate(w[t - 15], 18) ^ (w[t - 15] >> 3);
                var s1 = Rotate(w[t - 2], 17) ^ Rotate(w[t - 2], 19) ^ (w[t - 2] >> 10);
                w[t] = w[t - 16] + s0 + w[t - 7] + s1;
            }

            uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
            for (var t = 0; t < 64; t++)
            {
                var t1 = hh + (Rotate(e, 6) ^ Rotate(e, 11) ^ Rotate(e, 25)) + ((e & f) ^ (~e & g)) + K[t] + w[t];
                var t2 = (Rotate(a, 2) ^ Rotate(a, 13) ^ Rotate(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
                hh = g;
                g = f;
                f = e;
                e = d + t1;
                d = c;
                c = b;
                b = a;
                a = t1 + t2;
            }

            h[0] += a;
            h[1] += b;
            h[2] += c;
            h[3] += d;
            h[4] += e;
            h[5] += f;
            h[6] += g;
            h[7] += hh;
        }

        private static uint Rotate(uint x, int n) => (x >> n) | (x << (32 - n));
    }
}
