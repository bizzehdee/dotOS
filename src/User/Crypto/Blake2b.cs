#nullable enable

using System;

namespace DotOS.Crypto
{
    /// <summary>
    /// BLAKE2b (RFC 7693) without a key, of data that comes in parts of any size: what <see cref="Argon2id"/> is made of.
    /// What it does depends on how much data there is, and not on what is in it.
    /// </summary>
    public sealed class Blake2b
    {
        public const int MaxHashBytes = 64;

        private const int BlockBytes = 128;
        private const int Rounds = 12;
        private const int WordBytes = 8;
        private const ulong Parameters = 0x01010000;        // one hash of the whole, no key; and its length (section 2.5)

        // Section 2.6: as SHA-512 starts.
        private static readonly ulong[] Initial =
        {
            0x6A09E667F3BCC908UL, 0xBB67AE8584CAA73BUL, 0x3C6EF372FE94F82BUL, 0xA54FF53A5F1D36F1UL,
            0x510E527FADE682D1UL, 0x9B05688C2B3E6C1FUL, 0x1F83D9ABFB41BD6BUL, 0x5BE0CD19137E2179UL,
        };

        // Section 2.7. The last two rounds are as the first two.
        private static readonly byte[] Order =
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
            11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
            7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
            9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
            2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
            12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
            13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
            6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
            10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
        };

        private readonly ulong[] _state = new ulong[8];
        private readonly ulong[] _work = new ulong[16];
        private readonly ulong[] _words = new ulong[16];
        private readonly byte[] _block = new byte[BlockBytes];
        private readonly int _hashBytes;
        private int _filled;
        private ulong _bytes;

        /// <param name="hashBytes">At most <see cref="MaxHashBytes"/>, which more is taken for. A shorter hash is another one, not the start of the long one.</param>
        public Blake2b(int hashBytes)
        {
            _hashBytes = Math.Max(1, Math.Min(hashBytes, MaxHashBytes));
            Array.Copy(Initial, _state, _state.Length);
            _state[0] ^= Parameters ^ (uint)_hashBytes;
        }

        public void Append(ReadOnlySpan<byte> data)
        {
            while (data.Length != 0)
            {
                // A full block stays until more comes, since the last one is treated otherwise.
                if (_filled == BlockBytes)
                {
                    _bytes += BlockBytes;
                    Compress(false);
                    _filled = 0;
                }

                var part = Math.Min(BlockBytes - _filled, data.Length);
                data.Slice(0, part).CopyTo(_block.AsSpan(_filled));
                _filled += part;
                data = data.Slice(part);
            }
        }

        /// <summary>The hash of all that was appended. Nothing can be appended after it, and nothing of the data is left here.</summary>
        public void Finish(Span<byte> hash)
        {
            _bytes += (uint)_filled;
            _block.AsSpan(_filled).Clear();
            Compress(true);
            for (var i = 0; i < _state.Length; i++)
                LittleEndian.Write64(_block.AsSpan(i * WordBytes), _state[i]);
            _block.AsSpan(0, _hashBytes).CopyTo(hash);
            Array.Clear(_state, 0, _state.Length);
            Array.Clear(_work, 0, _work.Length);
            Array.Clear(_words, 0, _words.Length);
            Array.Clear(_block, 0, _block.Length);
        }

        // Function F (section 3.2). The upper half of the count of bytes stays 0.
        private void Compress(bool isLast)
        {
            for (var i = 0; i < _words.Length; i++)
                _words[i] = LittleEndian.Read64(_block.AsSpan(i * WordBytes));
            Array.Copy(_state, 0, _work, 0, 8);
            Array.Copy(Initial, 0, _work, 8, 8);
            _work[12] ^= _bytes;
            if (isLast)
                _work[14] = ~_work[14];
            for (var round = 0; round < Rounds; round++)
            {
                var order = Order.AsSpan(round % 10 * 16, 16);
                Mix(0, 4, 8, 12, order[0], order[1]);
                Mix(1, 5, 9, 13, order[2], order[3]);
                Mix(2, 6, 10, 14, order[4], order[5]);
                Mix(3, 7, 11, 15, order[6], order[7]);
                Mix(0, 5, 10, 15, order[8], order[9]);
                Mix(1, 6, 11, 12, order[10], order[11]);
                Mix(2, 7, 8, 13, order[12], order[13]);
                Mix(3, 4, 9, 14, order[14], order[15]);
            }

            for (var i = 0; i < _state.Length; i++)
                _state[i] ^= _work[i] ^ _work[i + 8];
        }

        // Function G (section 3.1).
        private void Mix(int a, int b, int c, int d, int first, int second)
        {
            var v = _work;
            v[a] = v[a] + v[b] + _words[first];
            v[d] = RotatedRight(v[d] ^ v[a], 32);
            v[c] += v[d];
            v[b] = RotatedRight(v[b] ^ v[c], 24);
            v[a] = v[a] + v[b] + _words[second];
            v[d] = RotatedRight(v[d] ^ v[a], 16);
            v[c] += v[d];
            v[b] = RotatedRight(v[b] ^ v[c], 63);
        }

        internal static ulong RotatedRight(ulong value, int by) => value >> by | value << (64 - by);
    }
}
