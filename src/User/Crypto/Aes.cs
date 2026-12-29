#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// AES (FIPS 197, #93), only to encrypt, four blocks at a time. The usual tables are read at places that depend on the key, which others on the machine
    /// can see in the caches. Here nothing is looked up: the 64 bytes are eight planes, plane i with bit i of each byte, and every step is the same few
    /// operations on whole planes.
    /// </summary>
    internal sealed class Aes
    {
        public const int BlockBytes = 16;
        public const int BatchBytes = 4 * BlockBytes;

        private const int Planes = 8;
        private const ulong FirstRow = 0x1111_1111_1111_1111;       // of each column, a nibble; a block is 16 bits

        private readonly ulong[] _keys;                     // eight planes for each round, the same key for all four blocks
        private readonly int _rounds;
        private readonly ulong[] _state = new ulong[Planes];
        private readonly ulong[] _t = new ulong[Planes];
        private readonly ulong[] _u = new ulong[Planes];
        private readonly ulong[] _v = new ulong[Planes];
        private readonly ulong[] _product = new ulong[(2 * Planes) - 1];

        /// <param name="key">16 or 32 bytes.</param>
        public Aes(ReadOnlySpan<byte> key)
        {
            _rounds = (key.Length / 4) + 6;
            _keys = new ulong[(_rounds + 1) * Planes];
            Expand(key);
        }

        public void Clear()
        {
            Array.Clear(_keys, 0, _keys.Length);
            foreach (var each in new[] { _state, _t, _u, _v, _product })
                Array.Clear(each, 0, each.Length);
        }

        /// <summary>Encrypts <see cref="BatchBytes"/>, each block by itself.</summary>
        public void Encrypt(ReadOnlySpan<byte> blocks, Span<byte> output)
        {
            ToPlanes(blocks, _state);
            AddKey(0);
            for (var round = 1; round < _rounds; round++)
            {
                Substitute(_state);
                ShiftRows();
                MixColumns();
                AddKey(round);
            }

            Substitute(_state);
            ShiftRows();
            AddKey(_rounds);
            FromPlanes(_state, output);
        }

        private void AddKey(int round)
        {
            for (var i = 0; i < Planes; i++)
                _state[i] ^= _keys[(round * Planes) + i];
        }

        // §5.2, with the words as bytes, and the S-box computed as for the text.
        private void Expand(ReadOnlySpan<byte> key)
        {
            var words = key.Length / 4;
            var bytes = new byte[(_rounds + 1) * BlockBytes];
            key.CopyTo(bytes);
            var batch = new byte[BatchBytes];
            var constant = 1;
            for (var i = words; i < 4 * (_rounds + 1); i++)
            {
                var isFirst = i % words == 0;
                bytes.AsSpan((i - 1) * 4, 4).CopyTo(batch);
                if (isFirst || (words == 8 && i % words == 4))
                {
                    ToPlanes(batch, _state);
                    Substitute(_state);
                    FromPlanes(_state, batch);
                }

                for (var j = 0; j < 4; j++)
                    bytes[(4 * i) + j] = (byte)(bytes[(4 * (i - words)) + j] ^ batch[isFirst ? (j + 1) % 4 : j]);
                if (!isFirst)
                    continue;
                bytes[4 * i] ^= (byte)constant;
                constant = (constant << 1) ^ ((constant >> 7) * 0x11B);
            }

            for (var round = 0; round <= _rounds; round++)
            {
                for (var i = 0; i < BatchBytes; i++)
                    batch[i] = bytes[(round * BlockBytes) + (i % BlockBytes)];
                ToPlanes(batch, _keys.AsSpan(round * Planes, Planes));
            }

            Array.Clear(bytes, 0, bytes.Length);
            Array.Clear(batch, 0, batch.Length);
        }

        // §5.1.1: the inverse in GF(2^8), which is x^254, then a map of its bits. 254 = 2 + 12 + 240.
        private void Substitute(ulong[] x)
        {
            Square(x, _t);                                  // 2
            Multiply(_t, x, _u);                            // 3
            Square(_u, _v);
            Square(_v, _v);                                 // 12
            Multiply(_v, _t, _t);                           // 14
            Multiply(_v, _u, _u);                           // 15
            for (var i = 0; i < 4; i++)
                Square(_u, _u);                             // 240
            Multiply(_u, _t, _v);                           // 254
            for (var i = 0; i < Planes; i++)
                x[i] = _v[i] ^ _v[(i + 4) % 8] ^ _v[(i + 5) % 8] ^ _v[(i + 6) % 8] ^ _v[(i + 7) % 8] ^ (0UL - ((0x63UL >> i) & 1));
        }

        private void Multiply(ulong[] a, ulong[] b, ulong[] result)
        {
            Array.Clear(_product, 0, _product.Length);
            for (var i = 0; i < Planes; i++)
            {
                for (var j = 0; j < Planes; j++)
                    _product[i + j] ^= a[i] & b[j];
            }

            Reduce(result);
        }

        // Each bit goes to twice its place.
        private void Square(ulong[] a, ulong[] result)
        {
            for (var i = 0; i < Planes - 1; i++)
            {
                _product[2 * i] = a[i];
                _product[(2 * i) + 1] = 0;
            }

            _product[2 * (Planes - 1)] = a[Planes - 1];
            Reduce(result);
        }

        // Modulo x^8 + x^4 + x^3 + x + 1.
        private void Reduce(ulong[] result)
        {
            for (var i = _product.Length - 1; i >= Planes; i--)
            {
                _product[i - 4] ^= _product[i];
                _product[i - 5] ^= _product[i];
                _product[i - 7] ^= _product[i];
                _product[i - 8] ^= _product[i];
            }

            for (var i = 0; i < Planes; i++)
                result[i] = _product[i];
        }

        // Row r goes r columns to the left. Byte r + 4c of a block is bit r + 4c of its 16.
        private void ShiftRows()
        {
            for (var i = 0; i < Planes; i++)
            {
                var x = _state[i];
                _state[i] = (x & FirstRow)
                    | ((x >> 4) & 0x0222_0222_0222_0222) | ((x << 12) & 0x2000_2000_2000_2000)
                    | ((x >> 8) & 0x0044_0044_0044_0044) | ((x << 8) & 0x4400_4400_4400_4400)
                    | ((x >> 12) & 0x0008_0008_0008_0008) | ((x << 4) & 0x8880_8880_8880_8880);
            }
        }

        // Each byte becomes 2a + 3b + c + d, of the bytes from it on down its column: 2(a + b) + b + (c + d).
        private void MixColumns()
        {
            for (var i = 0; i < Planes; i++)
            {
                var next = Down(_state[i]);
                _t[i] = _state[i] ^ next;
                _u[i] = next ^ Down(Down(_t[i]));
            }

            var top = _t[Planes - 1];
            for (var i = 0; i < Planes; i++)
                _state[i] = _u[i] ^ (i == 0 ? 0 : _t[i - 1]) ^ (((0x1B >> i) & 1) != 0 ? top : 0);
        }

        // For each byte the one below it in its column, round to the first.
        private static ulong Down(ulong plane) => ((plane >> 1) & ~(FirstRow << 3)) | ((plane & FirstRow) << 3);

        private static void ToPlanes(ReadOnlySpan<byte> bytes, Span<ulong> planes)
        {
            for (var i = 0; i < Planes; i++)
            {
                var row = Transpose(LittleEndian.Read64(bytes.Slice(8 * i)));
                for (var j = 0; j < Planes; j++)
                    planes[j] = (planes[j] & ~(0xFFUL << (8 * i))) | (((row >> (8 * j)) & 0xFF) << (8 * i));
            }
        }

        private static void FromPlanes(ReadOnlySpan<ulong> planes, Span<byte> bytes)
        {
            for (var i = 0; i < Planes; i++)
            {
                var row = 0UL;
                for (var j = 0; j < Planes; j++)
                    row |= ((planes[j] >> (8 * i)) & 0xFF) << (8 * j);
                LittleEndian.Write64(bytes.Slice(8 * i), Transpose(row));
            }
        }

        // Eight bytes as a square of bits: bit i of byte j changes places with bit j of byte i.
        private static ulong Transpose(ulong x)
        {
            var swap = (x ^ (x >> 7)) & 0x00AA_00AA_00AA_00AA;
            x ^= swap ^ (swap << 7);
            swap = (x ^ (x >> 14)) & 0x0000_CCCC_0000_CCCC;
            x ^= swap ^ (swap << 14);
            swap = (x ^ (x >> 28)) & 0x0000_0000_F0F0_F0F0;
            return x ^ swap ^ (swap << 28);
        }
    }
}
