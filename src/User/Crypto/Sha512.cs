#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>SHA-512 (FIPS 180-4, section 6.4) of data that is all there; <see cref="Sha512Hasher"/> takes it in parts.</summary>
    public static class Sha512
    {
        public const int HashBytes = 64;

        public static byte[] Hash(ReadOnlySpan<byte> data)
        {
            var hasher = new Sha512Hasher();
            hasher.Append(data);
            return hasher.Finish();
        }
    }
}
