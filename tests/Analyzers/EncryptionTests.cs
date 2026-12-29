using System.Numerics;
using System.Security.Cryptography;
using DotKernel.Crypto;
using Xunit;
using DotNet = System.Security.Cryptography;

namespace DotKernel.Tests.Analyzers;

/// <summary>What TLS needs of DotKernel.Crypto (#93), against .NET's, or against another implementation where .NET has none.</summary>
public sealed class EncryptionTests
{
    private readonly Random _random = new(93);

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(32)]
    public void EncryptionIsDotNets(int aesKeyBytes)
    {
        foreach (var length in Enumerable.Range(0, 200).Concat([1023, 4096, 16385]))
        {
            var key = Bytes(aesKeyBytes == 0 ? 32 : aesKeyBytes);
            var nonce = Bytes(12);
            var associated = Bytes(_random.Next(0, 40));
            var text = Bytes(length);
            Aead ours = aesKeyBytes == 0 ? DotKernel.Crypto.ChaCha20Poly1305.Create(key)! : DotKernel.Crypto.AesGcm.Create(key)!;
            var expected = new byte[length + 16];
            if (aesKeyBytes == 0)
            {
                using var theirs = new DotNet.ChaCha20Poly1305(key);
                theirs.Encrypt(nonce, text, expected.AsSpan(0, length), expected.AsSpan(length), associated);
            }
            else
            {
                using var theirs = new DotNet.AesGcm(key, 16);
                theirs.Encrypt(nonce, text, expected.AsSpan(0, length), expected.AsSpan(length), associated);
            }

            var actual = new byte[length + 16];
            Assert.True(ours.TrySeal(nonce, associated, text, actual));
            Assert.Equal(expected, actual);

            // In its own place, as TLS does it.
            Assert.True(ours.TryOpen(nonce, associated, actual, actual.AsSpan(0, length)));
            Assert.Equal(text, actual[..length]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnyChangeIsRefusedAndNothingComesOut(bool isAes)
    {
        var key = Bytes(32);
        Aead aead = isAes ? DotKernel.Crypto.AesGcm.Create(key)! : DotKernel.Crypto.ChaCha20Poly1305.Create(key)!;
        var (nonce, associated, sealedText) = (Bytes(12), Bytes(5), new byte[23 + 16]);
        Assert.True(aead.TrySeal(nonce, associated, Bytes(23), sealedText));
        var output = new byte[23];
        foreach (var part in new[] { nonce, associated, sealedText })
        {
            for (var bit = 0; bit < part.Length * 8; bit++)
            {
                part[bit / 8] ^= (byte)(1 << (bit % 8));
                Assert.False(aead.TryOpen(nonce, associated, sealedText, output));
                part[bit / 8] ^= (byte)(1 << (bit % 8));
            }
        }

        Assert.Equal(new byte[23], output);
        Assert.False(aead.TryOpen(nonce, associated, sealedText.AsSpan(1), output.AsSpan(1)));
        Assert.False(aead.TryOpen(nonce, associated, new byte[15], []));
        Assert.False(aead.TryOpen(nonce.AsSpan(1), associated, sealedText, output));
        Assert.False(aead.TrySeal(nonce, associated, output, new byte[23]));
        Assert.True(aead.TryOpen(nonce, associated, sealedText, output));
        foreach (var length in new[] { 0, 15, 24, 31, 33 })
        {
            Assert.Null(DotKernel.Crypto.AesGcm.Create(new byte[length]));
            Assert.Null(DotKernel.Crypto.ChaCha20Poly1305.Create(new byte[length]));
        }

        aead.Clear();
        Assert.False(aead.TryOpen(nonce, associated, sealedText, output));
    }

    [Fact]
    public void AMessageThatFillsTheFieldGetsTheRightTag()
    {
        // Numbers next to 2^130 - 5 are where a carry is easily lost: all bits of the message are set.
        for (var round = 0; round < 2000; round++)
        {
            var (key, nonce) = (Bytes(32), Bytes(12));
            var ours = DotKernel.Crypto.ChaCha20Poly1305.Create(key)!;
            // What comes out encrypted is all ones.
            var stream = new byte[64 + 16];
            Assert.True(ours.TrySeal(nonce, [], new byte[64], stream));
            var text = stream[..64].Select(each => (byte)~each).ToArray();
            using var theirs = new DotNet.ChaCha20Poly1305(key);
            var (encrypted, tag, actual) = (new byte[64], new byte[16], new byte[80]);
            theirs.Encrypt(nonce, text, encrypted, tag);
            Assert.True(ours.TrySeal(nonce, [], text, actual));
            Assert.Equal([.. encrypted, .. tag], actual);
        }
    }

    [Fact]
    public void KeysAreMadeAsDotNetMakesThem()
    {
        foreach (var (kind, name) in new[] { (HashKind.Sha256, HashAlgorithmName.SHA256), (HashKind.Sha384, HashAlgorithmName.SHA384), (HashKind.Sha512, HashAlgorithmName.SHA512) })
        {
            foreach (var length in new[] { 0, 1, 12, 32, 48, 49, 64, 100, 255 * Hashes.Bytes(kind) })
            {
                var (secret, salt, info) = (Bytes(_random.Next(1, 80)), Bytes(_random.Next(0, 200)), Bytes(_random.Next(0, 80)));
                var key = Hkdf.Extract(kind, salt, secret);
                Assert.Equal(HKDF.Extract(name, secret, salt), key);
                var output = new byte[length];
                Assert.True(Hkdf.TryExpand(kind, key, info, output));
                if (length != 0)
                    Assert.Equal(HKDF.Expand(name, key, length, info), output);
            }

            Assert.False(Hkdf.TryExpand(kind, new byte[32], [], new byte[(255 * Hashes.Bytes(kind)) + 1]));
        }
    }

    [Fact]
    public void BothSidesAgreeAsTheReferenceDoes()
    {
        for (var round = 0; round < 60; round++)
        {
            var (first, second) = (Bytes(32), Bytes(32));
            var agreed = X25519.Agree(first, X25519.PublicKey(second)!);
            Assert.Equal(agreed, X25519.Agree(second, X25519.PublicKey(first)!));
            Assert.Equal(Crypto25519Reference.X25519(first, Crypto25519Reference.X25519(second, [9, .. new byte[31]])), agreed);
            var any = Bytes(32);                            // mostly no public key of anybody, and with the highest bit set
            Assert.Equal(Crypto25519Reference.X25519(first, any), X25519.Agree(first, any));
        }
    }

    [Fact]
    public void AThousandTimesOverItIsStillRight()
    {
        // RFC 7748 §5.2.
        byte[] k = [9, .. new byte[31]];
        var u = k;
        for (var i = 0; i < 1000; i++)
            (k, u) = (X25519.Agree(k, u)!, k);
        Assert.Equal("684cf59ba83309552800ef566f2f4d3c1c3887c49360e3875f2eb94d99532c51", Encodings.ToHex(k));
    }

    [Fact]
    public void PointsThatGiveEverybodyTheSameAreRefused()
    {
        var p = Crypto25519Reference.P;
        foreach (var point in new[] { 0, 1, p - 1, p, p + 1 })
            Assert.Null(X25519.Agree(Bytes(32), Crypto25519Reference.Bytes(point)));
        foreach (var hex in new[] { "e0eb7a7c3b41b8ae1656e3faf19fc46ada098deb9c32b1fd866205165f49b800", "5f9c95bca3508c24b1d0b1559c83ef5b04445cc4581c8e86d8224eddd09f1157" })
            Assert.Null(X25519.Agree(Bytes(32), Convert.FromHexString(hex)));
        Assert.Null(X25519.Agree(Bytes(31), Bytes(32)));
        Assert.Null(X25519.Agree(Bytes(32), Bytes(33)));
        Assert.Null(X25519.PublicKey(Bytes(31)));
    }

    [Fact]
    public void SignaturesAreTheReferencesAndNoOthersAreTaken()
    {
        for (var round = 0; round < 30; round++)
        {
            var (key, message) = (Bytes(32), Bytes(_random.Next(0, 300)));
            var (publicKey, expected) = Crypto25519Reference.Sign(key, message);
            Assert.Equal(publicKey, Ed25519.PublicKey(key));
            var signature = Ed25519.Sign(key, message)!;
            Assert.Equal(expected, signature);
            Assert.True(Ed25519.Verify(publicKey, message, signature));
            Assert.False(Ed25519.Verify(publicKey, [.. message, 0], signature));
            foreach (var part in new[] { signature, publicKey })
            {
                var bit = _random.Next(part.Length * 8);
                part[bit / 8] ^= (byte)(1 << (bit % 8));
                Assert.False(Ed25519.Verify(publicKey, message, signature));
                part[bit / 8] ^= (byte)(1 << (bit % 8));
            }

            // S + L gives the same point: whoever sees a signature could make another.
            var s = Crypto25519Reference.Number(signature.AsSpan(32)) + Crypto25519Reference.L;
            Assert.False(Ed25519.Verify(publicKey, message, [.. signature[..32], .. Crypto25519Reference.Bytes(s)]));
        }

        Assert.Null(Ed25519.Sign(Bytes(31), []));
        Assert.Null(Ed25519.PublicKey(Bytes(33)));
        Assert.False(Ed25519.Verify(Bytes(31), [], Bytes(64)));
        Assert.False(Ed25519.Verify(Bytes(32), [], Bytes(63)));
        // y is the prime plus one, another way to write the neutral point.
        Assert.False(Ed25519.Verify(Crypto25519Reference.Bytes(Crypto25519Reference.P + 1), [], [1, .. new byte[63]]));
        // x is 0, and has no sign.
        Assert.False(Ed25519.Verify([1, .. new byte[30], 0x80], [], [1, .. new byte[63]]));
    }

    [Fact]
    public void P256TakesDotNetsSignaturesWithEveryHash()
    {
        using var named = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var curve = named.ExportExplicitParameters(false).Curve;
        Assert.Equal(new[] { curve.Prime!, curve.Order!, curve.B!, curve.G.X!, curve.G.Y! },
            new[] { P256.Curve.Prime, P256.Curve.Order, P256.Curve.B, P256.Curve.Gx, P256.Curve.Gy }.Select(BigEndian));
        for (var round = 0; round < 40; round++)
        {
            using var signer = ECDsa.Create(round % 4 == 3 ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
            var is256 = round % 4 != 3;
            var q = signer.ExportParameters(false).Q;
            var digest = Bytes(round % 3 == 0 ? 32 : round % 3 == 1 ? 48 : 64);
            var signature = signer.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            bool Verify(byte[] d, byte[] s) => is256 ? P256.Verify(d, s, q.X, q.Y) : P384.Verify(d, s, q.X, q.Y);
            Assert.True(Verify(digest, signature), $"round {round}");
            digest[0] ^= 1;
            Assert.False(Verify(digest, signature));
            digest[0] ^= 1;
            signature[_random.Next(signature.Length)] ^= 4;
            Assert.False(Verify(digest, signature));
        }

        var key = named.ExportParameters(false).Q;
        Assert.False(P256.Verify(Bytes(32), new byte[64], key.X, key.Y));
        Assert.False(P256.Verify(Bytes(32), new byte[64], key.X, key.X));
        Assert.False(P256.Verify([], named.SignHash(Bytes(32)), key.X, key.Y));
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(2049)]                                      // the encoded message has another length than the modulus
    [InlineData(3072)]
    [InlineData(4096)]
    public void RsaTakesDotNetsSignatures(int bits)
    {
        using var signer = bits % 8 == 0 ? RSA.Create(bits) : Odd(bits);
        var parameters = signer.ExportParameters(false);
        var key = RsaPublicKey.Create([0, .. parameters.Modulus!], parameters.Exponent)!;
        Assert.Equal(bits, key.Bits);
        foreach (var (kind, name) in new[] { (HashKind.Sha256, HashAlgorithmName.SHA256), (HashKind.Sha384, HashAlgorithmName.SHA384), (HashKind.Sha512, HashAlgorithmName.SHA512) })
        {
            var digest = Bytes(Hashes.Bytes(kind));
            var older = signer.SignHash(digest, name, RSASignaturePadding.Pkcs1);
            var newer = signer.SignHash(digest, name, RSASignaturePadding.Pss);
            Assert.True(key.VerifiesPkcs1(kind, digest, older));
            Assert.True(key.VerifiesPss(kind, digest, newer));
            Assert.False(key.VerifiesPss(kind, digest, older));
            Assert.False(key.VerifiesPkcs1(kind, digest, newer));
            Assert.False(key.VerifiesPkcs1(kind == HashKind.Sha256 ? HashKind.Sha384 : HashKind.Sha256, digest, older));
            Assert.False(key.VerifiesPss(kind, digest, newer[1..]));
            Assert.False(key.VerifiesPss(kind, digest, [0, .. newer]));
            digest[^1] ^= 1;
            Assert.False(key.VerifiesPkcs1(kind, digest, older) || key.VerifiesPss(kind, digest, newer));
            digest[^1] ^= 1;
            foreach (var signature in new[] { older, newer })
                signature[_random.Next(1, signature.Length)] ^= 1;
            Assert.False(key.VerifiesPkcs1(kind, digest, older) || key.VerifiesPss(kind, digest, newer));
        }

        // A number past the modulus is no signature, though its remainder might be.
        Assert.False(key.VerifiesPkcs1(HashKind.Sha256, Bytes(32), [.. Enumerable.Repeat((byte)255, (bits + 7) / 8)]));
    }

    [Fact]
    public void WeakRsaKeysAreRefused()
    {
        using var shorter = RSA.Create(1024);
        using var good = RSA.Create(2048);
        var modulus = good.ExportParameters(false).Modulus!;
        Assert.Null(RsaPublicKey.Create(shorter.ExportParameters(false).Modulus, [1, 0, 1]));
        Assert.NotNull(RsaPublicKey.Create(modulus, [1, 0, 1]));
        foreach (byte[] exponent in new byte[][] { [], [0], [1], [3], [1, 0, 0], [1, 0, 0, 0, 1] })
            Assert.Null(RsaPublicKey.Create(modulus, exponent));
        Assert.Null(RsaPublicKey.Create([.. modulus[..^1], (byte)(modulus[^1] & 0xFE)], [1, 0, 1]));
        Assert.Null(RsaPublicKey.Create([(byte)(modulus[0] & 0x7F), .. modulus[1..]], [1, 0, 1]));      // 2047 bits
        Assert.Null(RsaPublicKey.Create(new byte[600], [1, 0, 1]));
        Assert.Null(RsaPublicKey.Create([.. modulus, .. modulus, .. modulus], [1, 0, 1]));
    }

    [Fact]
    public void APaddingWithARoomyHashIsRefused()
    {
        // Bleichenbacher's forgery needs a check that does not look at what is behind the hash; here the block is made with the private key.
        using var signer = RSA.Create(2048);
        var parameters = signer.ExportParameters(true);
        var digest = Bytes(32);
        byte[] name = [0x30, 49, 0x30, 13, 6, 9, 0x60, 0x86, 0x48, 1, 0x65, 3, 4, 2, 1, 5, 0, 4, 32];
        byte[] right = [0, 1, .. Enumerable.Repeat((byte)255, 256 - 3 - 51), 0, .. name, .. digest];
        byte[] wrong = [0, 1, .. Enumerable.Repeat((byte)255, 8), 0, .. name, .. digest, .. new byte[256 - 11 - 51]];
        var key = RsaPublicKey.Create(parameters.Modulus, parameters.Exponent)!;
        Assert.True(key.VerifiesPkcs1(HashKind.Sha256, digest, Raise(right)));
        Assert.False(key.VerifiesPkcs1(HashKind.Sha256, digest, Raise(wrong)));

        byte[] Raise(byte[] block)
        {
            var value = BigInteger.ModPow(Big(block), Big(parameters.D!), Big(parameters.Modulus!)).ToByteArray(isUnsigned: true, isBigEndian: true);
            return [.. new byte[256 - value.Length], .. value];
        }

        static BigInteger Big(byte[] bytes) => new(bytes, isUnsigned: true, isBigEndian: true);
    }

    // .NET makes only keys of whole bytes, but takes others.
    private RSA Odd(int bits)
    {
        BigInteger e = 65537;
        BigInteger p, q;
        do
            p = Prime((bits / 2) + 1);
        while (((p - 1) % e).IsZero);
        do
            q = Prime(bits - (bits / 2) - 1);
        while (((q - 1) % e).IsZero);
        var phi = (p - 1) * (q - 1);
        var d = BigInteger.One;
        for (BigInteger k = 1; ; k++)
        {
            if (((k * phi) + 1) % e == 0)
            {
                d = ((k * phi) + 1) / e;
                break;
            }
        }

        var half = ((bits / 2) + 8) / 8;
        return RSA.Create(new RSAParameters
        {
            Modulus = Padded(p * q, (bits + 7) / 8), Exponent = [1, 0, 1], D = Padded(d, (bits + 7) / 8), P = Padded(p, half), Q = Padded(q, half),
            DP = Padded(d % (p - 1), half), DQ = Padded(d % (q - 1), half), InverseQ = Padded(BigInteger.ModPow(q, p - 2, p), half),
        });
    }

    private static byte[] Padded(BigInteger value, int length)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        return [.. new byte[length - bytes.Length], .. bytes];
    }

    // With the two highest bits set, so that a product has all the bits of both.
    private BigInteger Prime(int bits)
    {
        while (true)
        {
            var candidate = (new BigInteger(Bytes((bits / 8) + 1), isUnsigned: true) % BigInteger.Pow(2, bits - 2)) | (BigInteger.Pow(2, bits - 1) + BigInteger.Pow(2, bits - 2)) | 1;
            if (Enumerable.Range(1, 500).Any(i => (candidate % ((2 * i) + 1)).IsZero))
                continue;
            if (new BigInteger[] { 2, 3, 5, 7 }.All(a => BigInteger.ModPow(a, candidate - 1, candidate).IsOne))
                return candidate;
        }
    }

    private static byte[] BigEndian(uint[] limbs)
    {
        var bytes = new byte[limbs.Length * 4];
        Limbs.ToBigEndian(limbs, bytes);
        return bytes;
    }

    private byte[] Bytes(int length)
    {
        var bytes = new byte[length];
        _random.NextBytes(bytes);
        return bytes;
    }
}
