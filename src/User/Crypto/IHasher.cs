#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>What <see cref="Hmac"/> needs of a hash.</summary>
    internal interface IHasher
    {
        /// <summary>How much of the data is worked on at a time.</summary>
        int BlockBytes { get; }

        int HashBytes { get; }

        void Append(ReadOnlySpan<byte> data);

        /// <summary>The hash; the next <see cref="Append"/> starts another.</summary>
        byte[] Finish();
    }
}
