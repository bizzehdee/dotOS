#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>SHA-384 (FIPS 180-4, sections 6.4 and 6.5): SHA-512's compression with its own initial value, truncated.</summary>
    public static class Sha384
    {
        public const int HashBytes = 48;
        private const int BlockBytes = 128;

        // The first 64 bits of the fractional parts of the cube roots of the first 80 primes (section 4.2.3).
        private static readonly ulong[] K =
        {
            0x428A2F98D728AE22UL, 0x7137449123EF65CDUL, 0xB5C0FBCFEC4D3B2FUL, 0xE9B5DBA58189DBBCUL,
            0x3956C25BF348B538UL, 0x59F111F1B605D019UL, 0x923F82A4AF194F9BUL, 0xAB1C5ED5DA6D8118UL,
            0xD807AA98A3030242UL, 0x12835B0145706FBEUL, 0x243185BE4EE4B28CUL, 0x550C7DC3D5FFB4E2UL,
            0x72BE5D74F27B896FUL, 0x80DEB1FE3B1696B1UL, 0x9BDC06A725C71235UL, 0xC19BF174CF692694UL,
            0xE49B69C19EF14AD2UL, 0xEFBE4786384F25E3UL, 0x0FC19DC68B8CD5B5UL, 0x240CA1CC77AC9C65UL,
            0x2DE92C6F592B0275UL, 0x4A7484AA6EA6E483UL, 0x5CB0A9DCBD41FBD4UL, 0x76F988DA831153B5UL,
            0x983E5152EE66DFABUL, 0xA831C66D2DB43210UL, 0xB00327C898FB213FUL, 0xBF597FC7BEEF0EE4UL,
            0xC6E00BF33DA88FC2UL, 0xD5A79147930AA725UL, 0x06CA6351E003826FUL, 0x142929670A0E6E70UL,
            0x27B70A8546D22FFCUL, 0x2E1B21385C26C926UL, 0x4D2C6DFC5AC42AEDUL, 0x53380D139D95B3DFUL,
            0x650A73548BAF63DEUL, 0x766A0ABB3C77B2A8UL, 0x81C2C92E47EDAEE6UL, 0x92722C851482353BUL,
            0xA2BFE8A14CF10364UL, 0xA81A664BBC423001UL, 0xC24B8B70D0F89791UL, 0xC76C51A30654BE30UL,
            0xD192E819D6EF5218UL, 0xD69906245565A910UL, 0xF40E35855771202AUL, 0x106AA07032BBD1B8UL,
            0x19A4C116B8D2D0C8UL, 0x1E376C085141AB53UL, 0x2748774CDF8EEB99UL, 0x34B0BCB5E19B48A8UL,
            0x391C0CB3C5C95A63UL, 0x4ED8AA4AE3418ACBUL, 0x5B9CCA4F7763E373UL, 0x682E6FF3D6B2B8A3UL,
            0x748F82EE5DEFB2FCUL, 0x78A5636F43172F60UL, 0x84C87814A1F0AB72UL, 0x8CC702081A6439ECUL,
            0x90BEFFFA23631E28UL, 0xA4506CEBDE82BDE9UL, 0xBEF9A3F7B2C67915UL, 0xC67178F2E372532BUL,
            0xCA273ECEEA26619CUL, 0xD186B8C721C0C207UL, 0xEADA7DD6CDE0EB1EUL, 0xF57D4F7FEE6ED178UL,
            0x06F067AA72176FBAUL, 0x0A637DC5A2C898A6UL, 0x113F9804BEF90DAEUL, 0x1B710B35131C471BUL,
            0x28DB77F523047D84UL, 0x32CAAB7B40C72493UL, 0x3C9EBE0A15C9BEBCUL, 0x431D67C49C100D4CUL,
            0x4CC5D4BECB3E42B6UL, 0x597F299CFC657E2AUL, 0x5FCB6FAB3AD6FAECUL, 0x6C44198C4A475817UL,
        };

        // The first 64 bits of the fractional parts of the square roots of the 9th to 16th primes (section 5.3.4).
        private static readonly ulong[] Initial =
        {
            0xCBBB9D5DC1059ED8UL, 0x629A292A367CD507UL, 0x9159015A3070DD17UL, 0x152FECD8F70E5939UL,
            0x67332667FFC00B31UL, 0x8EB44A8768581511UL, 0xDB0C2E0D64F98FA7UL, 0x47B5481DBEFA4FA4UL,
        };

        public static byte[] Hash(ReadOnlySpan<byte> data)
        {
            var h = new ulong[8];
            for (var i = 0; i < 8; i++)
                h[i] = Initial[i];
            var w = new ulong[80];
            var full = data.Length / BlockBytes;
            for (var b = 0; b < full; b++)
                Compress(h, w, data.Slice(b * BlockBytes, BlockBytes));

            // The tail, a 1 bit, zeros, and the length in bits as 128 bits big-endian; one or two blocks.
            var rest = data.Length - full * BlockBytes;
            var tail = new byte[rest + 1 + 16 <= BlockBytes ? BlockBytes : 2 * BlockBytes];
            data.Slice(full * BlockBytes).CopyTo(tail);
            tail[rest] = 0x80;
            var bits = (ulong)data.Length * 8;
            for (var i = 0; i < 8; i++)
                tail[tail.Length - 1 - i] = (byte)(bits >> (8 * i));
            for (var offset = 0; offset < tail.Length; offset += BlockBytes)
                Compress(h, w, new ReadOnlySpan<byte>(tail).Slice(offset, BlockBytes));

            var digest = new byte[HashBytes];
            for (var i = 0; i < 6; i++)
            {
                for (var j = 0; j < 8; j++)
                    digest[8 * i + j] = (byte)(h[i] >> (56 - 8 * j));
            }

            return digest;
        }

        private static void Compress(ulong[] h, ulong[] w, ReadOnlySpan<byte> block)
        {
            for (var t = 0; t < 16; t++)
            {
                ulong word = 0;
                for (var j = 0; j < 8; j++)
                    word = word << 8 | block[8 * t + j];
                w[t] = word;
            }

            for (var t = 16; t < 80; t++)
            {
                var s0 = Rotate(w[t - 15], 1) ^ Rotate(w[t - 15], 8) ^ (w[t - 15] >> 7);
                var s1 = Rotate(w[t - 2], 19) ^ Rotate(w[t - 2], 61) ^ (w[t - 2] >> 6);
                w[t] = w[t - 16] + s0 + w[t - 7] + s1;
            }

            ulong a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
            for (var t = 0; t < 80; t++)
            {
                var t1 = hh + (Rotate(e, 14) ^ Rotate(e, 18) ^ Rotate(e, 41)) + ((e & f) ^ (~e & g)) + K[t] + w[t];
                var t2 = (Rotate(a, 28) ^ Rotate(a, 34) ^ Rotate(a, 39)) + ((a & b) ^ (a & c) ^ (b & c));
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

        private static ulong Rotate(ulong x, int n) => (x >> n) | (x << (64 - n));
    }
}
