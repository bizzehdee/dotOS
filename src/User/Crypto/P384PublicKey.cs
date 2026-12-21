#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// A P-384 public key (#51): a point of the curve, read from the SubjectPublicKeyInfo DER (RFC 5480) or its PEM, as
    /// <c>dk-sign</c> writes the build key's public half. Its fingerprint is the SHA-256 of that DER in lower-case hex,
    /// as the signature record names it.
    /// </summary>
    public sealed class P384PublicKey
    {
        // SEQUENCE { SEQUENCE { id-ecPublicKey, secp384r1 }, BIT STRING { 0 unused bits, 0x04 (uncompressed) ... } }.
        private static readonly byte[] SpkiPrefix =
        {
            0x30, 0x76, 0x30, 0x10, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x05, 0x2B, 0x81, 0x04, 0x00,
            0x22, 0x03, 0x62, 0x00, 0x04,
        };

        private const string PemBegin = "-----BEGIN PUBLIC KEY-----";
        private const string PemEnd = "-----END PUBLIC KEY-----";

        private readonly byte[] _spki;

        private P384PublicKey(byte[] spki) => _spki = spki;

        public ReadOnlySpan<byte> X => new ReadOnlySpan<byte>(_spki).Slice(SpkiPrefix.Length, P384.CoordinateBytes);

        public ReadOnlySpan<byte> Y => new ReadOnlySpan<byte>(_spki).Slice(SpkiPrefix.Length + P384.CoordinateBytes, P384.CoordinateBytes);

        public string Fingerprint => Encodings.ToHex(Sha256.Hash(_spki));

        /// <summary>The key in <paramref name="spki"/>; null unless it is exactly a P-384 key whose point lies on the curve.</summary>
        public static P384PublicKey? FromSpki(ReadOnlySpan<byte> spki)
        {
            if (spki.Length != SpkiPrefix.Length + 2 * P384.CoordinateBytes)
                return null;
            for (var i = 0; i < SpkiPrefix.Length; i++)
            {
                if (spki[i] != SpkiPrefix[i])
                    return null;
            }

            var copy = spki.ToArray();
            var key = new P384PublicKey(copy);
            return P384.IsOnCurve(key.X, key.Y) ? key : null;
        }

        /// <summary>The key in a PEM "PUBLIC KEY" block; null for anything else.</summary>
        public static P384PublicKey? FromPem(string pem)
        {
            var begin = pem.IndexOf(PemBegin);
            var end = pem.IndexOf(PemEnd);
            if (begin < 0 || end < begin)
                return null;
            var body = new char[end - begin];
            var length = 0;
            for (var i = begin + PemBegin.Length; i < end; i++)
            {
                var c = pem[i];
                if (c != '\n' && c != '\r' && c != ' ')
                    body[length++] = c;
            }

            var der = Encodings.FromBase64(new string(body, 0, length));
            return der == null ? null : FromSpki(der);
        }

        /// <summary>Whether <paramref name="signature"/> (P1363) signs <paramref name="message"/> (hashed with SHA-384) under this key.</summary>
        public bool Verifies(ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) => P384.Verify(Sha384.Hash(message), signature, X, Y);
    }
}
