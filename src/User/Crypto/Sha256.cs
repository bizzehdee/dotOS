#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>SHA-256 (FIPS 180-4, section 6.2) of data that is all there; <see cref="Sha256Hasher"/> takes it in parts.</summary>
    public static class Sha256
    {
        public const int HashBytes = 32;

        public static byte[] Hash(ReadOnlySpan<byte> data)
        {
            var hasher = new Sha256Hasher();
            hasher.Append(data);
            return hasher.Finish();
        }
    }
}
