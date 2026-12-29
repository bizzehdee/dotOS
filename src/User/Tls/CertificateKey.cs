#nullable enable

using System;
using DotKernel.Crypto;

namespace DotKernel.Tls
{
    /// <summary>The public key of a certificate (#93): RSA, P-256, P-384 or Ed25519.</summary>
    internal sealed class CertificateKey
    {
        /// <summary>RFC 8410 §3: an AlgorithmIdentifier with nothing but the name, for keys and for signatures.</summary>
        internal static readonly byte[] Ed25519Algorithm = { 0x30, 5, 6, 3, 0x2B, 0x65, 0x70 };

        private static readonly byte[] s_rsa = { 0x30, 13, 6, 9, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 1, 1, 1, 5, 0 };
        private static readonly byte[] s_p256 = { 0x30, 19, 6, 7, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 2, 1, 6, 8, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 3, 1, 7 };
        private static readonly byte[] s_p384 = { 0x30, 16, 6, 7, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 2, 1, 6, 5, 0x2B, 0x81, 4, 0, 0x22 };

        private const byte Uncompressed = 4;                // the only form of a point that certificates for the web may have

        private readonly RsaPublicKey? _rsa;
        private readonly byte[] _point = Array.Empty<byte>();   // x then y, or Ed25519's key

        private CertificateKey(RsaPublicKey rsa) => _rsa = rsa;

        private CertificateKey(byte[] point) => _point = point;

        /// <summary>Null for a key of another kind, or one that is none.</summary>
        /// <param name="subjectPublicKeyInfo">With its tag.</param>
        public static CertificateKey? FromInfo(byte[] subjectPublicKeyInfo)
        {
            var reader = new DerReader(subjectPublicKeyInfo);
            if (!reader.TryRead(DerReader.Sequence, out var info) || !reader.IsAtEnd || !info.TryRead(DerReader.Sequence, out _, out var algorithm)
                || !info.TryReadBits(out var bits, out var unused) || unused != 0 || !info.IsAtEnd)
                return null;
            var name = algorithm.Bytes;
            var key = bits.Bytes;
            if (name.SequenceEqual(s_rsa))
            {
                if (!bits.TryRead(DerReader.Sequence, out var numbers) || !bits.IsAtEnd || !numbers.TryReadNumber(out var modulus)
                    || !numbers.TryReadNumber(out var exponent) || !numbers.IsAtEnd)
                    return null;
                var rsa = RsaPublicKey.Create(modulus, exponent);
                return rsa == null ? null : new CertificateKey(rsa);
            }

            if (name.SequenceEqual(Ed25519Algorithm))
                return key.Length == Ed25519.KeyBytes ? new CertificateKey(key.ToArray()) : null;
            var coordinate = name.SequenceEqual(s_p256) ? P256.CoordinateBytes : name.SequenceEqual(s_p384) ? P384.CoordinateBytes : 0;
            if (coordinate == 0 || key.Length != 1 + (2 * coordinate) || key[0] != Uncompressed)
                return null;
            var x = key.Slice(1, coordinate);
            var y = key.Slice(1 + coordinate);
            if (!(coordinate == P256.CoordinateBytes ? P256.IsOnCurve(x, y) : P384.IsOnCurve(x, y)))
                return null;
            return new CertificateKey(key.Slice(1).ToArray());
        }

        /// <summary>Whether it is a signature of the data by this key, made that way.</summary>
        /// <param name="isHandshake">TLS 1.3 has one hash for each curve; certificates may have any.</param>
        public bool Verifies(SignatureMethod method, bool isHandshake, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
        {
            if (method.Kind == SignatureKind.Ed25519)
                return _rsa == null && _point.Length == Ed25519.KeyBytes && Ed25519.Verify(_point, data, signature);
            if (method.Kind == SignatureKind.None)
                return false;
            var digest = Hashes.Hash(method.Hash, data);
            if (_rsa != null)
                return method.Kind == SignatureKind.RsaPss ? _rsa.VerifiesPss(method.Hash, digest, signature)
                    : method.Kind == SignatureKind.RsaPkcs1 && _rsa.VerifiesPkcs1(method.Hash, digest, signature);
            var coordinate = _point.Length / 2;
            if (method.Kind != SignatureKind.Ecdsa || coordinate is not (P256.CoordinateBytes or P384.CoordinateBytes)
                || (isHandshake && Hashes.Bytes(method.Hash) != coordinate))
                return false;
            var fixedForm = new byte[2 * coordinate];
            if (!TryReadPair(signature.ToArray(), fixedForm))
                return false;
            var x = _point.AsSpan(0, coordinate);
            var y = _point.AsSpan(coordinate);
            return coordinate == P256.CoordinateBytes ? P256.Verify(digest, fixedForm, x, y) : P384.Verify(digest, fixedForm, x, y);
        }

        // ECDSA-Sig-Value (RFC 3279 §2.2.3), two numbers, as r then s of the same length.
        private static bool TryReadPair(byte[] signature, Span<byte> pair)
        {
            var reader = new DerReader(signature);
            if (!reader.TryRead(DerReader.Sequence, out var numbers) || !reader.IsAtEnd || !numbers.TryReadNumber(out var r) || !numbers.TryReadNumber(out var s)
                || !numbers.IsAtEnd)
                return false;
            var half = pair.Length / 2;
            if (r.Length > half || s.Length > half)
                return false;
            r.CopyTo(pair.Slice(half - r.Length));
            s.CopyTo(pair.Slice(pair.Length - s.Length));
            return true;
        }
    }
}
