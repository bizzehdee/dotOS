#nullable enable

using System;
using DotKernel.Crypto;

namespace DotKernel.Tls
{
    internal enum SignatureKind : byte
    {
        /// <summary>One that is not taken, such as any with SHA-1.</summary>
        None,
        RsaPkcs1,
        RsaPss,
        Ecdsa,
        Ed25519,
    }

    /// <summary>How something is signed: as certificates name it (RFC 5280 §4.1.1.2), and as TLS does (RFC 8446 §4.2.3).</summary>
    internal readonly struct SignatureMethod
    {
        public SignatureMethod(SignatureKind kind, HashKind hash)
        {
            Kind = kind;
            Hash = hash;
        }

        public SignatureKind Kind { get; }

        public HashKind Hash { get; }

        /// <param name="algorithm">An AlgorithmIdentifier with its tag.</param>
        public static SignatureMethod FromCertificate(ReadOnlySpan<byte> algorithm)
        {
            foreach (var hash in new[] { HashKind.Sha256, HashKind.Sha384, HashKind.Sha512 })
            {
                if (algorithm.SequenceEqual(Rsa((byte)(11 + (int)hash))))
                    return new SignatureMethod(SignatureKind.RsaPkcs1, hash);
                if (algorithm.SequenceEqual(new byte[] { 0x30, 10, 6, 8, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 4, 3, (byte)(2 + (int)hash) }))
                    return new SignatureMethod(SignatureKind.Ecdsa, hash);
                if (algorithm.SequenceEqual(Pss(hash, true)) || algorithm.SequenceEqual(Pss(hash, false)))
                    return new SignatureMethod(SignatureKind.RsaPss, hash);
            }

            return algorithm.SequenceEqual(CertificateKey.Ed25519Algorithm) ? new SignatureMethod(SignatureKind.Ed25519, HashKind.Sha512) : default;
        }

        /// <param name="scheme">A SignatureScheme that a server may sign the handshake with, so none of PKCS #1 v1.5.</param>
        public static SignatureMethod FromScheme(ushort scheme) => scheme switch
        {
            0x0403 => new SignatureMethod(SignatureKind.Ecdsa, HashKind.Sha256),
            0x0503 => new SignatureMethod(SignatureKind.Ecdsa, HashKind.Sha384),
            0x0804 => new SignatureMethod(SignatureKind.RsaPss, HashKind.Sha256),
            0x0805 => new SignatureMethod(SignatureKind.RsaPss, HashKind.Sha384),
            0x0806 => new SignatureMethod(SignatureKind.RsaPss, HashKind.Sha512),
            0x0807 => new SignatureMethod(SignatureKind.Ed25519, HashKind.Sha512),
            _ => default,
        };

        // PKCS #1 with a NULL behind it.
        private static byte[] Rsa(byte last) => new byte[] { 0x30, 13, 6, 9, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 1, 1, last, 5, 0 };

        // RSASSA-PSS with the same hash for the mask and a salt as long as it. The hash's name may have a NULL behind it or not (RFC 4055 §2.1).
        private static byte[] Pss(HashKind hash, bool hasNull)
        {
            var name = new byte[] { 0x30, (byte)(hasNull ? 13 : 11), 6, 9, 0x60, 0x86, 0x48, 1, 0x65, 3, 4, 2, (byte)(1 + (int)hash) };
            var encoded = new ByteQueue();
            encoded.Append(new byte[] { 0x30, (byte)(hasNull ? 0x41 : 0x3D), 6, 9, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 1, 1, 10, 0x30, (byte)(hasNull ? 0x34 : 0x30) });
            encoded.Append(new byte[] { 0xA0, (byte)(hasNull ? 15 : 13) });
            AppendName();
            encoded.Append(new byte[] { 0xA1, (byte)(hasNull ? 28 : 26), 0x30, (byte)(hasNull ? 26 : 24), 6, 9, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 1, 1, 8 });
            AppendName();
            encoded.Append(new byte[] { 0xA2, 3, 2, 1, (byte)Hashes.Bytes(hash) });
            return encoded.Bytes.ToArray();

            void AppendName()
            {
                encoded.Append(name);
                if (hasNull)
                    encoded.Append(new byte[] { 5, 0 });
            }
        }
    }
}
