#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>A hash of FIPS 180-4, for what works with any of them (#93).</summary>
    public enum HashKind : byte
    {
        Sha256,
        Sha384,
        Sha512,
    }

    public static class Hashes
    {
        public static int Bytes(HashKind kind) => kind == HashKind.Sha256 ? Sha256.HashBytes : kind == HashKind.Sha384 ? Sha384.HashBytes : Sha512.HashBytes;

        public static byte[] Hash(HashKind kind, ReadOnlySpan<byte> data)
        {
            var hasher = New(kind);
            hasher.Append(data);
            return hasher.Finish();
        }

        internal static IHasher New(HashKind kind) => kind == HashKind.Sha256 ? new Sha256Hasher() : kind == HashKind.Sha384 ? Sha512Hasher.ForSha384() : new Sha512Hasher();
    }
}
