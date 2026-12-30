using System.Security.Cryptography;
using System.Text;
using DotOS.Crypto;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// The user-mode crypto library (#51) against .NET's System.Security.Cryptography: SHA-256 and SHA-384 over many lengths,
/// P-384's constants, ECDSA signatures over random keys and messages with every way of tampering, keys off the curve,
/// and driver signature records made by dk-sign's own Signer.
/// </summary>
public sealed class CryptoTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dk-crypto-" + Guid.NewGuid().ToString("N"));

    public CryptoTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void HashesMatchDotNetAtEveryLengthAroundTheBlocks()
    {
        var random = new Random(51);
        var lengths = Enumerable.Range(0, 300).Concat([1000, 4095, 4096, 65537, 1 << 20]);
        foreach (var length in lengths)
        {
            var data = new byte[length];
            random.NextBytes(data);
            Assert.Equal(SHA256.HashData(data), Sha256.Hash(data));
            Assert.Equal(SHA384.HashData(data), Sha384.Hash(data));
            Assert.Equal(SHA512.HashData(data), Sha512.Hash(data));
        }
    }

    [Fact]
    public void ThePublishedVectorsAreRight() => Assert.Empty(DotOS.Tests.Crypto.CryptoVectors.FirstFailure());

    // Made with Python's hashlib.
    [Theory]
    [InlineData(0, "786a02f742015903c6c6fd852552d272912f4740e15847618a86e217f71f5419d25e1031afee585313896444934eb04b903a685b1448b755d56f701afe9be2ce")]
    [InlineData(3, "3d8c3d594928271f44aad7a04b177154806867bcf918e1549c0bc16f9da2b09b")]
    [InlineData(128, "2319e3789c47e2daa5fe807f61bec2a1a6537fa03f19ff32e87eecbfd64b7e0e8ccff439ac333b040f19b0c4ddd11a61e24ac1fe0f10a039806c5dcc0da3d115")]
    [InlineData(129, "a7bf25f1599102ab631e3052e8303a2c097d1a7e")]
    [InlineData(1000, "c11e1c0340bd7e5a1b275f1230c962fad215ecb1391486e74e31b960a2f2996381a5fad092da06841d5f26e38f6ecfeaf441acbcd1c2de61aef121e7927175f5")]
    public void Blake2bIsThatOfOthers(int length, string expected)
    {
        var data = Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();
        foreach (var part in (int[])[1, 7, 128, 1000])
        {
            var hash = new byte[expected.Length / 2];
            var hasher = new Blake2b(hash.Length);
            for (var at = 0; at < length; at += part)
                hasher.Append(data.AsSpan(at, Math.Min(part, length - at)));
            hasher.Finish(hash);
            Assert.Equal(expected, Convert.ToHexStringLower(hash));
        }
    }

    // Made with OpenSSL 3.5's "kdf" command.
    [Theory]
    [InlineData("pin1234", "0102030405060708090a0b0c0d0e0f10", 64, 3, 1, "BB48C8CE8AF9BB5C32C8CA9F803A762C2071CB91CAAD3296559AB6AE3B53BFC8")]
    [InlineData("x", "0102030405060708", 1024, 1, 1, "9C99DF9D5453F2D4EC760F684B34C9D7A050D8058DA62D32023D62C20186C34E")]
    [InlineData("correct-horse", "0102030405060708090a0b0c0d0e0f10", 777, 2, 3,
        "1BFFB629DDC3BFF476F04EB98B56821108D80EC0C284A8340D4C81374EFB64D0D21019A0DFE47C5C55BB710BF4330FB201293D84F55EAEA1B6E1C0BB27B2186D57F58F0EF0F21057FA7748CF141DC4B4")]
    public void Argon2idIsThatOfOthers(string password, string salt, int kibibytes, int passes, int lanes, string expected)
    {
        var tag = new byte[expected.Length / 2];
        Assert.True(Argon2id.TryHash(Encoding.ASCII.GetBytes(password), Convert.FromHexString(salt), kibibytes, passes, lanes, tag));
        Assert.Equal(expected, Convert.ToHexString(tag));
    }

    [Fact]
    public void Argon2idTakesNoWeakInput()
    {
        Assert.False(Argon2id.TryHash([1], new byte[7], 64, 1, 1, new byte[32]));
        Assert.False(Argon2id.TryHash([1], new byte[8], 7, 1, 1, new byte[32]));
        Assert.False(Argon2id.TryHash([1], new byte[8], 64, 0, 1, new byte[32]));
        Assert.False(Argon2id.TryHash([1], new byte[8], 64, 1, 1, new byte[3]));
    }

    [Fact]
    public void PartsOfAnySizeGiveTheHashOfTheWhole()
    {
        var random = new Random(108);
        var small = new Sha256Hasher();
        var large = new Sha512Hasher();
        var shorter = Sha512Hasher.ForSha384();
        for (var round = 0; round < 500; round++)
        {
            // The same three go on from one hash to the next: nothing of the one before may be left.
            var data = new byte[random.Next(0, 1000)];
            random.NextBytes(data);
            for (var at = 0; at < data.Length;)
            {
                var part = Math.Min(random.Next(0, 300), data.Length - at);
                small.Append(data.AsSpan(at, part));
                large.Append(data.AsSpan(at, part));
                shorter.Append(data.AsSpan(at, part));
                at += part;
            }

            Assert.Equal(SHA256.HashData(data), small.Finish());
            Assert.Equal(SHA512.HashData(data), large.Finish());
            Assert.Equal(SHA384.HashData(data), shorter.Finish());
        }
    }

    [Fact]
    public void TagsMatchDotNetForKeysAroundTheBlocks()
    {
        var random = new Random(2104);
        foreach (var length in new[] { 0, 1, 20, 32, 63, 64, 65, 127, 128, 129, 300 })
        {
            var key = new byte[length];
            var data = new byte[random.Next(0, 400)];
            random.NextBytes(key);
            random.NextBytes(data);
            Assert.Equal(HMACSHA256.HashData(key, data), HmacSha256.Tag(key, data));
            Assert.Equal(HMACSHA384.HashData(key, data), HmacSha384.Tag(key, data));
            Assert.Equal(HMACSHA512.HashData(key, data), HmacSha512.Tag(key, data));
        }
    }

    [Fact]
    public void AnyChangeToATagIsRefused()
    {
        byte[] key = [1, 2, 3];
        byte[] data = [4, 5];
        var tag = HmacSha512.Tag(key, data);
        Assert.True(HmacSha512.Verifies(key, data, tag));
        for (var bit = 0; bit < tag.Length * 8; bit++)
        {
            var changed = (byte[])tag.Clone();
            changed[bit / 8] ^= (byte)(1 << (bit % 8));
            Assert.False(HmacSha512.Verifies(key, data, changed));
        }

        Assert.False(HmacSha512.Verifies(key, data, tag[..^1]));
        Assert.False(HmacSha512.Verifies(key, data, []));
        Assert.False(HmacSha512.Verifies([1, 2], data, tag));
        Assert.False(HmacSha512.Verifies(key, [4], tag));
        Assert.True(ConstantTime.AreEqual([], []));
    }

    [Fact]
    public void TheCurveConstantsAreDotNetsP384()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var curve = key.ExportExplicitParameters(false).Curve;
        Assert.Equal(curve.Prime, Bytes(P384.Curve.Prime));
        Assert.Equal(curve.Order, Bytes(P384.Curve.Order));
        Assert.Equal(curve.B, Bytes(P384.Curve.B));
        Assert.Equal(curve.G.X, Bytes(P384.Curve.Gx));
        Assert.Equal(curve.G.Y, Bytes(P384.Curve.Gy));
        Assert.True(P384.IsOnCurve(curve.G.X, curve.G.Y));
    }

    [Fact]
    public void SignaturesFromDotNetVerifyAndEveryTamperingIsRefused()
    {
        var random = new Random(384);
        for (var round = 0; round < 40; round++)
        {
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            var key = P384PublicKey.FromSpki(signer.ExportSubjectPublicKeyInfo());
            Assert.NotNull(key);
            var message = new byte[random.Next(0, 200)];
            random.NextBytes(message);
            var signature = signer.SignData(message, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            Assert.True(key.Verifies(message, signature), $"round {round}: a good signature was refused");

            var otherMessage = (byte[])message.Clone();
            if (otherMessage.Length == 0)
                otherMessage = [1];
            else
                otherMessage[random.Next(otherMessage.Length)] ^= 0x01;
            Assert.False(key.Verifies(otherMessage, signature), $"round {round}: a changed message verified");

            var otherSignature = (byte[])signature.Clone();
            otherSignature[random.Next(signature.Length)] ^= 0x80;
            Assert.False(key.Verifies(message, otherSignature), $"round {round}: a changed signature verified");

            using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            Assert.False(P384PublicKey.FromSpki(stranger.ExportSubjectPublicKeyInfo())!.Verifies(message, signature), $"round {round}: another key verified");
        }
    }

    [Fact]
    public void ScalarsOutOfRangeAndKeysOffTheCurveAreRefused()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var key = P384PublicKey.FromSpki(signer.ExportSubjectPublicKeyInfo())!;
        var message = "a message"u8.ToArray();
        var signature = signer.SignData(message, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var order = Bytes(P384.Curve.Order);

        Assert.False(key.Verifies(message, [.. new byte[48], .. signature[48..]]));       // r = 0
        Assert.False(key.Verifies(message, [.. signature[..48], .. new byte[48]]));       // s = 0
        Assert.False(key.Verifies(message, [.. order, .. signature[48..]]));              // r = n
        Assert.False(key.Verifies(message, [.. signature[..48], .. order]));              // s = n
        Assert.False(key.Verifies(message, signature[..95]));                              // short

        var spki = signer.ExportSubjectPublicKeyInfo();
        spki[^1] ^= 0x01;                                                                  // y off the curve
        Assert.Null(P384PublicKey.FromSpki(spki));
        Assert.Null(P384PublicKey.FromSpki(spki[..^1]));
        using var otherCurve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Null(P384PublicKey.FromSpki(otherCurve.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void APemKeyReadsBackWithDkSignsFingerprint()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var key = P384PublicKey.FromPem(signer.ExportSubjectPublicKeyInfoPem());
        Assert.NotNull(key);
        Assert.Equal(Signer.Fingerprint(signer), key.Fingerprint);
        Assert.Null(P384PublicKey.FromPem("-----BEGIN PUBLIC KEY-----\nnot base64!\n-----END PUBLIC KEY-----"));
        Assert.Null(P384PublicKey.FromPem("no key here"));
    }

    [Fact]
    public void DkSignsDriverRecordsVerifyAndEveryMismatchIsNamed()
    {
        var keys = Path.Combine(_directory, "keys");
        Signer.EnsureKey(keys);
        var elf = Path.Combine(_directory, "driver.elf");
        var manifest = Path.Combine(_directory, "driver.manifest");
        File.WriteAllBytes(elf, RandomNumberGenerator.GetBytes(5000));
        File.WriteAllText(manifest, "name = test\nversion = 1.0.0\n");
        var record = Signer.Sign(elf, "test", "Driver", keys, manifest);
        var key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(keys, Signer.PublicKeyFile)))!;
        var recordBytes = Encoding.UTF8.GetBytes(record);
        var elfBytes = File.ReadAllBytes(elf);
        var manifestBytes = File.ReadAllBytes(manifest);

        Assert.Null(DriverSignature.Failure(elfBytes, manifestBytes, recordBytes, key));
        Assert.Null(DriverSignature.Failure(elfBytes, manifestBytes, Encoding.UTF8.GetBytes(record.Replace("\n", "\r\n")), key));

        var changedElf = (byte[])elfBytes.Clone();
        changedElf[100] ^= 1;
        Assert.Equal("the ELF does not match the record", DriverSignature.Failure(changedElf, manifestBytes, recordBytes, key));
        Assert.Equal("the manifest does not match the record", DriverSignature.Failure(elfBytes, "name = other\n"u8, recordBytes, key));
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Equal("signed with another key", DriverSignature.Failure(elfBytes, manifestBytes, recordBytes, P384PublicKey.FromSpki(stranger.ExportSubjectPublicKeyInfo())!));
        var renamed = Encoding.UTF8.GetBytes(record.Replace("name test", "name evil"));
        Assert.Equal("the signature does not verify", DriverSignature.Failure(elfBytes, manifestBytes, renamed, key));
        Assert.Equal("the record is not a signature record", DriverSignature.Failure(elfBytes, manifestBytes, "hello\n"u8, key));
    }

    [Fact]
    public void AnAppRecordMustNameTheProgramAndItsKind()
    {
        var keys = Path.Combine(_directory, "keys");
        Signer.EnsureKey(keys);
        var elf = Path.Combine(_directory, "app.elf");
        var manifest = Path.Combine(_directory, "app.manifest");
        File.WriteAllBytes(elf, RandomNumberGenerator.GetBytes(3000));
        File.WriteAllText(manifest, "services = time\n");
        var record = Encoding.UTF8.GetBytes(Signer.Sign(elf, "policy-app", "App", keys, manifest));
        var key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(keys, Signer.PublicKeyFile)))!;
        var elfBytes = File.ReadAllBytes(elf);
        var manifestBytes = File.ReadAllBytes(manifest);

        Assert.Null(DriverSignature.Failure(elfBytes, manifestBytes, record, key, "policy-app", "App"));
        Assert.Equal("the record names another program", DriverSignature.Failure(elfBytes, manifestBytes, record, key, "greedy-app", "App"));
        Assert.Equal("the record is for another kind of program", DriverSignature.Failure(elfBytes, manifestBytes, record, key, "policy-app", "Subsystem"));
        Assert.Equal("the manifest does not match the record",
            DriverSignature.Failure(elfBytes, "services = time, console\n"u8, record, key, "policy-app", "App"));
    }

    private static byte[] Bytes(uint[] limbs)
    {
        var bytes = new byte[48];
        for (var i = 0; i < 12; i++)
        {
            var at = 48 - 4 * (i + 1);
            bytes[at] = (byte)(limbs[i] >> 24);
            bytes[at + 1] = (byte)(limbs[i] >> 16);
            bytes[at + 2] = (byte)(limbs[i] >> 8);
            bytes[at + 3] = (byte)limbs[i];
        }

        return bytes;
    }
}
