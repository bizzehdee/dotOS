#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>SHA-384 (FIPS 180-4, section 6.5) of data that is all there; <see cref="Sha512Hasher"/> takes it in parts.</summary>
    public static class Sha384
    {
        public const int HashBytes = 48;

        public static byte[] Hash(ReadOnlySpan<byte> data)
        {
            var hasher = Sha512Hasher.ForSha384();
            hasher.Append(data);
            return hasher.Finish();
        }
    }
}
