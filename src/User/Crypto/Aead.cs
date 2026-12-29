#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// Encryption that also shows any change (RFC 5116, #93). A nonce must never be used twice with the same key: with these two that gives the
    /// messages away, and the means to forge others. One thread at a time.
    /// </summary>
    public abstract class Aead
    {
        public const int NonceBytes = 12;
        public const int TagBytes = 16;

        /// <summary>Encrypts, and puts the tag behind it.</summary>
        /// <param name="associated">What is not encrypted, but may not be changed either.</param>
        /// <param name="output">As long as the text and the tag. It may begin where the text does, and not overlap it otherwise.</param>
        /// <returns>False when a length is wrong.</returns>
        public bool TrySeal(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> associated, ReadOnlySpan<byte> text, Span<byte> output)
        {
            if (nonce.Length != NonceBytes || output.Length != text.Length + TagBytes)
                return false;
            Start(nonce);
            Apply(text, output);
            WriteTag(associated, output.Slice(0, text.Length), output.Slice(text.Length));
            return true;
        }

        /// <summary>Decrypts what nobody has changed.</summary>
        /// <param name="sealedText">The encrypted text with its tag.</param>
        /// <param name="output">As long as the text alone. It may begin where the encrypted one does.</param>
        /// <returns>False when it was changed, or is of another key, nonce or associated data. Then nothing is written.</returns>
        public bool TryOpen(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> associated, ReadOnlySpan<byte> sealedText, Span<byte> output)
        {
            if (nonce.Length != NonceBytes || sealedText.Length < TagBytes || output.Length != sealedText.Length - TagBytes)
                return false;
            Start(nonce);
            var text = sealedText.Slice(0, output.Length);
            var tag = new byte[TagBytes];
            WriteTag(associated, text, tag);
            if (!ConstantTime.AreEqual(tag, sealedText.Slice(output.Length)))
                return false;
            Apply(text, output);
            return true;
        }

        /// <summary>Forgets the key.</summary>
        public abstract void Clear();

        private protected abstract void Start(ReadOnlySpan<byte> nonce);

        /// <summary>The text with the key stream over it, from its start.</summary>
        private protected abstract void Apply(ReadOnlySpan<byte> text, Span<byte> output);

        private protected abstract void WriteTag(ReadOnlySpan<byte> associated, ReadOnlySpan<byte> encrypted, Span<byte> tag);
    }
}
