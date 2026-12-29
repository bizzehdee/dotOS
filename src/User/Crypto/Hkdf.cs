#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>Keys made from a secret (RFC 5869, #93). As with <see cref="HmacSha256"/>, the time depends only on lengths.</summary>
    public static class Hkdf
    {
        private const int MostBlocks = 255;

        /// <summary>A key that is as good as random, from a secret that need not be.</summary>
        public static byte[] Extract(HashKind hash, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> secret) => Hmac.Hash(Hashes.New(hash), salt, secret);

        /// <summary>Keys for several uses from one of <see cref="Extract"/>, another for each <paramref name="info"/>.</summary>
        /// <param name="output">At most 255 times as long as the hash; false when it is longer.</param>
        public static bool TryExpand(HashKind hash, ReadOnlySpan<byte> key, ReadOnlySpan<byte> info, Span<byte> output)
        {
            var hashBytes = Hashes.Bytes(hash);
            if (output.Length > MostBlocks * hashBytes)
                return false;
            var hasher = Hashes.New(hash);
            // Each block is a tag of the one before, the info and a number.
            var input = new byte[hashBytes + info.Length + 1];
            info.CopyTo(input.AsSpan(hashBytes));
            var from = hashBytes;                           // the first has none before it
            for (var at = 0; at < output.Length; at += hashBytes)
            {
                input[input.Length - 1]++;
                var block = Hmac.Hash(hasher, key, input.AsSpan(from));
                new ReadOnlySpan<byte>(block).Slice(0, Math.Min(hashBytes, output.Length - at)).CopyTo(output.Slice(at));
                block.AsSpan().CopyTo(input);
                Array.Clear(block, 0, block.Length);
                from = 0;
            }

            Array.Clear(input, 0, input.Length);
            return true;
        }
    }
}
