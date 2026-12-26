#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>HMAC with SHA-256 (RFC 2104, RFC 4231): says that data comes from someone with the key, and is unchanged.</summary>
    public static class HmacSha256
    {
        public const int TagBytes = Sha256.HashBytes;

        /// <summary>The tag of <paramref name="data"/>. A key should be random, and as long as the tag.</summary>
        public static byte[] Tag(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data) => Hmac.Hash(new Sha256Hasher(), key, data);

        /// <summary>Whether <paramref name="tag"/> is the whole tag of <paramref name="data"/>; a shortened one is refused.</summary>
        public static bool Verifies(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, ReadOnlySpan<byte> tag) =>
            ConstantTime.AreEqual(Tag(key, data), tag);
    }
}
