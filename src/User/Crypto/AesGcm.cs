#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>AES with a key of 128 or 256 bits in Galois/Counter Mode (NIST SP 800-38D, #93). <see cref="ChaCha20Poly1305"/> is faster where there is a choice.</summary>
    public sealed class AesGcm : Aead
    {
        private readonly Aes _aes;
        private readonly Ghash _ghash;
        private readonly byte[] _counters = new byte[Aes.BatchBytes];
        private readonly byte[] _stream = new byte[Aes.BatchBytes];

        /// <param name="key">16 or 32 bytes; null for another length.</param>
        public static AesGcm? Create(ReadOnlySpan<byte> key) => key.Length is 16 or 32 ? new AesGcm(key) : null;

        private AesGcm(ReadOnlySpan<byte> key)
        {
            _aes = new Aes(key);
            _aes.Encrypt(_counters, _stream);               // zeros still
            _ghash = new Ghash(_stream);
        }

        public override void Clear()
        {
            _aes.Clear();
            _ghash.Clear();
            Array.Clear(_stream, 0, _stream.Length);
        }

        private protected override void Start(ReadOnlySpan<byte> nonce)
        {
            for (var i = 0; i < Aes.BatchBytes; i += Aes.BlockBytes)
                nonce.CopyTo(_counters.AsSpan(i));
        }

        private protected override void Apply(ReadOnlySpan<byte> text, Span<byte> output)
        {
            var counter = 2u;                               // 1 is for the tag
            for (var at = 0; at < text.Length; at += Aes.BatchBytes)
            {
                Generate(counter);
                counter += Aes.BatchBytes / Aes.BlockBytes;
                var length = Math.Min(Aes.BatchBytes, text.Length - at);
                for (var i = 0; i < length; i++)
                    output[at + i] = (byte)(text[at + i] ^ _stream[i]);
            }
        }

        private protected override void WriteTag(ReadOnlySpan<byte> associated, ReadOnlySpan<byte> encrypted, Span<byte> tag)
        {
            _ghash.Start();
            _ghash.AppendPadded(associated);
            _ghash.AppendPadded(encrypted);
            _ghash.Finish((ulong)associated.Length * 8, (ulong)encrypted.Length * 8, tag);
            Generate(1);
            for (var i = 0; i < TagBytes; i++)
                tag[i] ^= _stream[i];
        }

        private void Generate(uint counter)
        {
            for (var i = 0; i < Aes.BatchBytes; i += Aes.BlockBytes, counter++)
            {
                _counters[i + 12] = (byte)(counter >> 24);
                _counters[i + 13] = (byte)(counter >> 16);
                _counters[i + 14] = (byte)(counter >> 8);
                _counters[i + 15] = (byte)counter;
            }

            _aes.Encrypt(_counters, _stream);
        }
    }
}
