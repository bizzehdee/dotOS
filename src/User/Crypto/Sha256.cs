#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>SHA-256 (FIPS 180-4, section 6.2), one-shot.</summary>
    public static class Sha256
    {
        public const int HashBytes = 32;
        private const int BlockBytes = 64;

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

        public static byte[] Hash(ReadOnlySpan<byte> data)
        {
            var h = new uint[8];
            for (var i = 0; i < 8; i++)
                h[i] = Initial[i];
            var w = new uint[64];
            var full = data.Length / BlockBytes;
            for (var b = 0; b < full; b++)
                Compress(h, w, data.Slice(b * BlockBytes, BlockBytes));

            // The tail, a 1 bit, zeros, and the length in bits as 64 bits big-endian; one or two blocks.
            var rest = data.Length - full * BlockBytes;
            var tail = new byte[rest + 1 + 8 <= BlockBytes ? BlockBytes : 2 * BlockBytes];
            data.Slice(full * BlockBytes).CopyTo(tail);
            tail[rest] = 0x80;
            var bits = (ulong)data.Length * 8;
            for (var i = 0; i < 8; i++)
                tail[tail.Length - 1 - i] = (byte)(bits >> (8 * i));
            for (var offset = 0; offset < tail.Length; offset += BlockBytes)
                Compress(h, w, new ReadOnlySpan<byte>(tail).Slice(offset, BlockBytes));

            var digest = new byte[HashBytes];
            for (var i = 0; i < 8; i++)
            {
                digest[4 * i] = (byte)(h[i] >> 24);
                digest[4 * i + 1] = (byte)(h[i] >> 16);
                digest[4 * i + 2] = (byte)(h[i] >> 8);
                digest[4 * i + 3] = (byte)h[i];
            }

            return digest;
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
