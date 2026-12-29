#nullable enable

using System;
using DotKernel.Crypto;

namespace DotKernel.Tls
{
    /// <summary>The three of RFC 8446 that this knows, the best first: ChaCha20 is the fastest here, as AES has no tables (#93).</summary>
    internal static class CipherSuite
    {
        public const ushort Aes128Gcm = 0x1301;
        public const ushort Aes256Gcm = 0x1302;
        public const ushort ChaCha20Poly1305 = 0x1303;

        public static readonly ushort[] All = { ChaCha20Poly1305, Aes128Gcm, Aes256Gcm };

        public static bool IsKnown(int suite)
        {
            foreach (var each in All)
            {
                if (each == suite)
                    return true;
            }

            return false;
        }

        public static HashKind Hash(ushort suite) => suite == Aes256Gcm ? HashKind.Sha384 : HashKind.Sha256;

        public static int KeyBytes(ushort suite) => suite == Aes128Gcm ? 16 : 32;

        public static Aead Create(ushort suite, ReadOnlySpan<byte> key) =>
            suite == ChaCha20Poly1305 ? Crypto.ChaCha20Poly1305.Create(key)! : (Aead)AesGcm.Create(key)!;
    }
}
