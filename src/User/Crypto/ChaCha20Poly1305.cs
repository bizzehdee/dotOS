#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>ChaCha20 with Poly1305 (RFC 8439, #93): additions, rotations and multiplications alone, so nothing in it depends on a secret but the values.</summary>
    public sealed class ChaCha20Poly1305 : Aead
    {
        public const int KeyBytes = 32;

        private const int BlockBytes = 64;
        private const int Words = 16;
        private const int CounterAt = 12;
        private const int DoubleRounds = 10;

        private readonly uint[] _state = new uint[Words];
        private readonly uint[] _working = new uint[Words];
        private readonly byte[] _block = new byte[BlockBytes];

        /// <param name="key">32 bytes; null for another length.</param>
        public static ChaCha20Poly1305? Create(ReadOnlySpan<byte> key) => key.Length == KeyBytes ? new ChaCha20Poly1305(key) : null;

        private ChaCha20Poly1305(ReadOnlySpan<byte> key)
        {
            // "expand 32-byte k"
            _state[0] = 0x61707865;
            _state[1] = 0x3320646E;
            _state[2] = 0x79622D32;
            _state[3] = 0x6B206574;
            for (var i = 0; i < KeyBytes / 4; i++)
                _state[4 + i] = LittleEndian.Read32(key.Slice(4 * i));
        }

        public override void Clear()
        {
            Array.Clear(_state, 0, Words);
            Array.Clear(_working, 0, Words);
            Array.Clear(_block, 0, BlockBytes);
        }

        private protected override void Start(ReadOnlySpan<byte> nonce)
        {
            for (var i = 0; i < NonceBytes / 4; i++)
                _state[CounterAt + 1 + i] = LittleEndian.Read32(nonce.Slice(4 * i));
        }

        private protected override void Apply(ReadOnlySpan<byte> text, Span<byte> output)
        {
            _state[CounterAt] = 1;                          // block 0 is the key of the tag
            for (var at = 0; at < text.Length; at += BlockBytes)
            {
                Generate();
                var length = Math.Min(BlockBytes, text.Length - at);
                for (var i = 0; i < length; i++)
                    output[at + i] = (byte)(text[at + i] ^ _block[i]);
                _state[CounterAt]++;
            }
        }

        private protected override void WriteTag(ReadOnlySpan<byte> associated, ReadOnlySpan<byte> encrypted, Span<byte> tag)
        {
            _state[CounterAt] = 0;
            Generate();
            var poly = new Poly1305(_block);
            poly.AppendPadded(associated);
            poly.AppendPadded(encrypted);
            var lengths = new byte[Poly1305.BlockBytes];
            LittleEndian.Write64(lengths, (ulong)associated.Length);
            LittleEndian.Write64(lengths.AsSpan(8), (ulong)encrypted.Length);
            poly.AppendPadded(lengths);
            poly.Finish(tag);
        }

        private void Generate()
        {
            var x = _working;
            for (var i = 0; i < Words; i++)
                x[i] = _state[i];
            for (var i = 0; i < DoubleRounds; i++)
            {
                Quarter(x, 0, 4, 8, 12);
                Quarter(x, 1, 5, 9, 13);
                Quarter(x, 2, 6, 10, 14);
                Quarter(x, 3, 7, 11, 15);
                Quarter(x, 0, 5, 10, 15);
                Quarter(x, 1, 6, 11, 12);
                Quarter(x, 2, 7, 8, 13);
                Quarter(x, 3, 4, 9, 14);
            }

            for (var i = 0; i < Words; i++)
                LittleEndian.Write32(_block.AsSpan(4 * i), x[i] + _state[i]);
        }

        private static void Quarter(uint[] x, int a, int b, int c, int d)
        {
            var p = x[a];
            var q = x[b];
            var r = x[c];
            var s = x[d];
            p += q;
            s = RotateLeft(s ^ p, 16);
            r += s;
            q = RotateLeft(q ^ r, 12);
            p += q;
            s = RotateLeft(s ^ p, 8);
            r += s;
            q = RotateLeft(q ^ r, 7);
            x[a] = p;
            x[b] = q;
            x[c] = r;
            x[d] = s;
        }

        private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));
    }
}
