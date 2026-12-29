using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotKernel.Tls;
using Xunit;
using Request = DotKernel.Tests.Analyzers.Tls.TestAuthority.Request;

namespace DotKernel.Tests.Analyzers.Tls;

/// <summary>Which certificates of a server are believed (#93): each rule with a certificate that breaks it and nothing else.</summary>
public sealed class CertificateTests : IDisposable
{
    private const string Host = "www.example.org";
    private static readonly long s_now = TestAuthority.Now.ToUnixTimeSeconds();

    private readonly TestAuthority _root = TestAuthority.Root();
    private readonly TestAuthority _middle;

    public CertificateTests() => _middle = Authority("CN=Middle").Sign(_root);

    public void Dispose()
    {
        _root.Dispose();
        _middle.Dispose();
    }

    [Fact]
    public void AServerIsBelievedThroughItsAuthorities()
    {
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(_root)));
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(_middle), _middle));
        var lower = Authority("CN=Lower").Sign(_middle);
        // In any order, with some that do not belong there, and with the root itself.
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(lower), _root, _middle, TestAuthority.Root("CN=Nobody"), lower));
        Assert.Equal(CertificateProblem.None, Check([Server().Sign(lower).Encoded, [1, 2, 3], lower.Encoded, _middle.Encoded]));
        Assert.Equal(CertificateProblem.NotTrusted, Check(Server().Sign(lower), lower));
        Assert.Equal(CertificateProblem.NotTrusted, Check(Server().Sign(_middle)));
    }

    [Fact]
    public void EveryKindOfKeyAndHashThatIsTakenWorks()
    {
        foreach (var key in new Func<AsymmetricAlgorithm>[] { () => RSA.Create(2048), () => RSA.Create(3072), () => ECDsa.Create(ECCurve.NamedCurves.nistP256), () => ECDsa.Create(ECCurve.NamedCurves.nistP384) })
        {
            foreach (var hash in new[] { HashAlgorithmName.SHA256, HashAlgorithmName.SHA384, HashAlgorithmName.SHA512 })
            {
                foreach (var padding in new[] { RSASignaturePadding.Pkcs1, RSASignaturePadding.Pss })
                {
                    using var root = new Request("CN=Test Root") { Key = key(), IsAuthority = true, Hash = hash, Padding = padding }.Sign(null);
                    using var server = new Request("CN=x") { Key = key(), Names = [Host], Hash = hash, Padding = padding }.Sign(root);
                    Assert.Equal(CertificateProblem.None, CertificateChain.Check([server.Encoded], ServerName.FromName(Host)!, Roots(root), s_now));
                }
            }
        }
    }

    [Fact]
    public void WeakKeysAndHashesAreRefused()
    {
        Assert.Equal(CertificateProblem.BadSignature, Check(new Request("CN=x") { Names = [Host], By = new Sha1Signer((ECDsa)_root.Key) }.Sign(_root)));
        Assert.Equal(CertificateProblem.WrongUse, Check(new Request("CN=x") { Names = [Host], Key = RSA.Create(1024) }.Sign(_root)));
        Assert.Equal(CertificateProblem.WrongUse, Check(new Request("CN=x") { Names = [Host], Key = ECDsa.Create(ECCurve.NamedCurves.nistP521) }.Sign(_root)));
        using var weak = new Request("CN=Weak") { Key = RSA.Create(1024), IsAuthority = true }.Sign(_root);
        Assert.Equal(CertificateProblem.NotAllowed, Check(Server().Sign(weak), weak));
        Assert.False(new RootList().Add(new Request("CN=Weak") { Key = RSA.Create(1024), IsAuthority = true }.Sign(null).Encoded));
    }

    [Fact]
    public void ItIsValidFromItsFirstSecondToItsLast()
    {
        var server = new Request("CN=x") { Names = [Host], From = TestAuthority.Now, Until = TestAuthority.Now.AddHours(1) }.Sign(_root);
        Assert.Equal(CertificateProblem.None, Check([server.Encoded], now: s_now));
        Assert.Equal(CertificateProblem.NotYetValid, Check([server.Encoded], now: s_now - 1));
        Assert.Equal(CertificateProblem.None, Check([server.Encoded], now: s_now + 3600));
        Assert.Equal(CertificateProblem.Expired, Check([server.Encoded], now: s_now + 3601));
        Assert.Equal(CertificateProblem.NoClock, Check([server.Encoded], now: 0));

        using var old = new Request("CN=Old") { IsAuthority = true, Until = TestAuthority.Now.AddDays(-1) }.Sign(_root);
        Assert.Equal(CertificateProblem.Expired, Check(Server().Sign(old), old));
        using var gone = new Request("CN=Gone") { IsAuthority = true, Until = TestAuthority.Now.AddDays(-1) }.Sign(null);
        Assert.Equal(CertificateProblem.Expired, CertificateChain.Check([Server().Sign(gone).Encoded], ServerName.FromName(Host)!, Roots(gone), s_now));
    }

    [Fact]
    public void AnAuthorityThatIsLetGoOfKeepsWhatItSignedBefore()
    {
        var server = Server().Sign(_root);
        var signed = new DateTimeOffset(server.Certificate.NotBefore).ToUnixTimeSeconds();
        foreach (var (last, expected) in new[] { (signed, CertificateProblem.None), (signed - 1, CertificateProblem.NotTrusted) })
        {
            var roots = new OneRoot(TrustedRoot.Create(_root.Certificate.PublicKey.ExportSubjectPublicKeyInfo(), long.MaxValue, last)!);
            Assert.Equal(expected, CertificateChain.Check([server.Encoded], ServerName.FromName(Host)!, roots, s_now));
        }
    }

    [Theory]
    [InlineData("www.example.org", "www.example.org", true)]
    [InlineData("WWW.Example.ORG", "www.example.org", true)]
    [InlineData("www.example.org.", "www.example.org", true)]
    [InlineData("www.example.org", "WWW.EXAMPLE.org", true)]
    [InlineData("www.example.org", "*.example.org", true)]
    [InlineData("example.org", "*.example.org", false)]
    [InlineData("a.www.example.org", "*.example.org", false)]
    [InlineData("www.example.org", "w*.example.org", false)]
    [InlineData("www.example.org", "www.*.org", false)]
    [InlineData("www.example.org", "*.org", false)]
    [InlineData("example.org", "*.org", false)]
    [InlineData("www.example.org", "*", false)]
    [InlineData("www.example.org", "example.org", false)]
    [InlineData("www.example.org", "www.example.org.evil.net", false)]
    [InlineData("www.example.org", "evilwww.example.org", false)]
    public void TheNameHasToBeTheServers(string wanted, string presented, bool isRight)
    {
        var server = new Request("CN=" + wanted) { Names = [presented] }.Sign(_root);
        Assert.Equal(isRight ? CertificateProblem.None : CertificateProblem.WrongName,
            CertificateChain.Check([server.Encoded], ServerName.FromName(wanted)!, Roots(_root), s_now));
    }

    [Fact]
    public void ANameInTheSubjectAloneDoesNotCount() => Assert.Equal(CertificateProblem.WrongName, Check(new Request("CN=" + Host).Sign(_root)));

    [Fact]
    public void AnAddressIsNoName()
    {
        foreach (var text in new[] { "192.0.2.1", "1", "", ".", "a..b", "-a b", "a/b", "b\u00FCcher.example", new string('a', 64) + ".org", string.Join('.', Enumerable.Repeat("abcdefgh", 30)) })
            Assert.Null(ServerName.FromName(text));
        Assert.Null(ServerName.FromAddress([1, 2, 3]));
        var server = new Request("CN=x") { Names = ["192.0.2.1"], Addresses = ["192.0.2.2", "2001:db8::1"] }.Sign(_root);
        CertificateProblem At(string address) => CertificateChain.Check([server.Encoded], ServerName.FromAddress(System.Net.IPAddress.Parse(address).GetAddressBytes())!, Roots(_root), s_now);
        Assert.Equal(CertificateProblem.None, At("192.0.2.2"));
        Assert.Equal(CertificateProblem.None, At("2001:db8::1"));
        Assert.Equal(CertificateProblem.WrongName, At("192.0.2.1"));
        Assert.Equal(CertificateProblem.WrongName, At("2001:db8::2"));
    }

    [Fact]
    public void OnlyACertificateForServersIsAServers()
    {
        Assert.Equal(CertificateProblem.WrongUse, Check(new Request("CN=x") { Names = [Host], Uses = ["1.3.6.1.5.5.7.3.2"] }.Sign(_root)));
        Assert.Equal(CertificateProblem.WrongUse, Check(new Request("CN=x") { Names = [Host], Uses = ["2.5.29.37.0"] }.Sign(_root)));
        Assert.Equal(CertificateProblem.WrongUse, Check(new Request("CN=x") { Names = [Host], Usage = X509KeyUsageFlags.KeyEncipherment }.Sign(_root)));
        Assert.Equal(CertificateProblem.None, Check(new Request("CN=x") { Names = [Host], Uses = [] }.Sign(_root)));
    }

    [Fact]
    public void OnlyAnAuthorityMaySign()
    {
        // The oldest mistake: a server that signs for another.
        var server = Server().Sign(_root);
        Assert.Equal(CertificateProblem.NotAllowed, Check(Server().Sign(Named(server, "CN=x")), server));
        using var noConstraints = new Request("CN=A") { IsAuthority = true, HasBasicConstraints = false }.Sign(_root);
        Assert.Equal(CertificateProblem.NotAllowed, Check(Server().Sign(noConstraints), noConstraints));
        using var mayNotSign = new Request("CN=B") { IsAuthority = true, Usage = X509KeyUsageFlags.CrlSign }.Sign(_root);
        Assert.Equal(CertificateProblem.NotAllowed, Check(Server().Sign(mayNotSign), mayNotSign));
        using var forMail = new Request("CN=C") { IsAuthority = true, More = [new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.4")], false)] }.Sign(_root);
        Assert.Equal(CertificateProblem.NotAllowed, Check(Server().Sign(forMail), forMail));
        using var forAny = new Request("CN=D") { IsAuthority = true, More = [new X509EnhancedKeyUsageExtension([new Oid("2.5.29.37.0")], false)] }.Sign(_root);
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(forAny), forAny));
    }

    [Theory]
    [InlineData(400, CertificateProblem.None)]
    [InlineData(1500, CertificateProblem.NotAllowed)]       // 2,250,000 comparisons, that a server could have us make for nothing
    public void NamesAreNotComparedWithoutEnd(int count, CertificateProblem expected)
    {
        var limits = Enumerable.Range(0, count).Select(i => (2, System.Text.Encoding.ASCII.GetBytes($"n{i}.example"))).ToArray();
        using var authority = new Request("CN=A") { IsAuthority = true, More = [TestAuthority.Constraints([], limits)] }.Sign(_root);
        Assert.Equal(expected, Check(new Request("CN=x") { Names = [Host, .. Enumerable.Range(0, count).Select(i => $"n{i}.example.org")] }.Sign(authority), authority));
    }

    [Fact]
    public void AnAuthorityHasOnlySoManyUnderIt()
    {
        using var last = new Request("CN=Last") { IsAuthority = true, PathLength = 0 }.Sign(_root);
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(last), last));
        using var tooMany = Authority("CN=Too Many").Sign(last);
        Assert.Equal(CertificateProblem.NotAllowed, Check(Server().Sign(tooMany), tooMany, last));
        // One that it gave itself, for a new key, does not count.
        using var renewed = Authority("CN=Last").Sign(last);
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(renewed), renewed, last));
    }

    [Fact]
    public void AForgedSignatureIsSeen()
    {
        // The same name as the root's, but another key.
        using var impostor = TestAuthority.Root();
        Assert.Equal(CertificateProblem.BadSignature, Check(Server().Sign(impostor), impostor));
        var server = Server().Sign(_root).Encoded;
        server[^1] ^= 1;
        Assert.Equal(CertificateProblem.BadSignature, Check([server]));
    }

    [Fact]
    public void WhatMustBeUnderstoodAndIsNotIsRefused()
    {
        var unknown = new X509Extension("1.2.3.4", [5, 0], true);
        Assert.Equal(CertificateProblem.UnknownExtension, Check(new Request("CN=x") { Names = [Host], More = [unknown] }.Sign(_root)));
        Assert.Equal(CertificateProblem.None, Check(new Request("CN=x") { Names = [Host], More = [new X509Extension("1.2.3.4", [5, 0], false)] }.Sign(_root)));
        using var authority = new Request("CN=A") { IsAuthority = true, More = [unknown] }.Sign(_root);
        Assert.Equal(CertificateProblem.UnknownExtension, Check(Server().Sign(authority), authority));
    }

    [Theory]
    [InlineData("example.org", "", "www.example.org", true)]
    [InlineData("example.org", "", "example.org", true)]
    [InlineData(".example.org", "", "www.example.org", true)]
    [InlineData("example.org", "", "www.example.net", false)]
    [InlineData("example.org", "", "badexample.org", false)]
    [InlineData("example.org", "", "*.example.org", true)]
    [InlineData("example.org", "", "*.org.example.net", false)]
    [InlineData("", "example.org", "www.example.org", false)]
    [InlineData("", "example.org", "www.example.net", true)]
    [InlineData("example.org", "www.example.org", "www.example.org", false)]
    [InlineData("example.org", "www.example.org", "mail.example.org", true)]
    [InlineData("example.org", "www.example.org", "*.example.org", false)]          // it would stand for www too
    [InlineData("example.org", "a.b.example.org", "*.b.example.org", false)]
    public void AnAuthorityIsHeldToItsNames(string permitted, string excluded, string name, bool isAllowed)
    {
        (int, byte[])[] List(string text) => text.Length == 0 ? [] : [(2, Encoding.ASCII.GetBytes(text))];
        using var authority = new Request("CN=A") { IsAuthority = true, More = [TestAuthority.Constraints(List(permitted), List(excluded))] }.Sign(_root);
        var wanted = name.Replace("*", "other", StringComparison.Ordinal);
        var expected = isAllowed ? CertificateProblem.None : CertificateProblem.NotAllowed;
        Assert.Equal(expected, Check(wanted, new Request("CN=x") { Names = [name] }.Sign(authority), authority));

        // Also for whom another authority under it signs, and when it is the root.
        using var lower = Authority("CN=Lower").Sign(authority);
        Assert.Equal(expected, Check(wanted, new Request("CN=x") { Names = [name] }.Sign(lower), lower, authority));
        using var root = new Request("CN=Test Root") { IsAuthority = true, More = [TestAuthority.Constraints(List(permitted), List(excluded))] }.Sign(null);
        Assert.Equal(expected, CertificateChain.Check([new Request("CN=x") { Names = [name] }.Sign(root).Encoded], ServerName.FromName(wanted)!, Roots(root), s_now));
    }

    [Fact]
    public void AnAuthorityIsHeldToItsAddressesAndSubjects()
    {
        using var inRange = new Request("CN=A") { IsAuthority = true, More = [TestAuthority.Constraints([(7, [192, 0, 2, 0, 255, 255, 255, 0])], [(7, [192, 0, 2, 128, 255, 255, 255, 128])])] }.Sign(_root);
        CertificateProblem At(string address) => CertificateChain.Check([new Request("CN=x") { Addresses = [address] }.Sign(inRange).Encoded, inRange.Encoded],
            ServerName.FromAddress(System.Net.IPAddress.Parse(address).GetAddressBytes())!, Roots(_root), s_now);
        Assert.Equal(CertificateProblem.None, At("192.0.2.5"));
        Assert.Equal(CertificateProblem.NotAllowed, At("192.0.2.200"));
        Assert.Equal(CertificateProblem.NotAllowed, At("192.0.3.5"));
        Assert.Equal(CertificateProblem.NotAllowed, At("2001:db8::1"));

        var organisation = new X500DistinguishedNameBuilder();
        organisation.AddOrganizationName("Example");
        using var ofOne = new Request("CN=B") { IsAuthority = true, More = [TestAuthority.Constraints([(4, organisation.Build().RawData)], [])] }.Sign(_root);
        var right = new X500DistinguishedNameBuilder();
        right.AddCommonName("x");
        right.AddOrganizationName("Example");
        Assert.Equal(CertificateProblem.None, Check(new Request(right.Build().Name) { Names = [Host] }.Sign(ofOne), ofOne));
        Assert.Equal(CertificateProblem.NotAllowed, Check(new Request("CN=x") { Names = [Host] }.Sign(ofOne), ofOne));

        using var notOfOne = new Request("CN=D") { IsAuthority = true, More = [TestAuthority.Constraints([], [(4, organisation.Build().RawData)])] }.Sign(_root);
        Assert.Equal(CertificateProblem.None, Check(new Request("CN=x") { Names = [Host] }.Sign(notOfOne), notOfOne));
        foreach (var name in new[] { "CN=x, O=Example", "CN=x, O=EXAMPLE " })     // another kind of string than the authority's
            Assert.Equal(CertificateProblem.NotAllowed, Check(new Request(name) { Names = [Host] }.Sign(notOfOne), notOfOne));

        // Names of a kind that is not known to this, but limited.
        using var ofMail = new Request("CN=C") { IsAuthority = true, More = [TestAuthority.Constraints([(1, "example.org"u8.ToArray())], [])] }.Sign(_root);
        Assert.Equal(CertificateProblem.None, Check(Server().Sign(ofMail), ofMail));
        Assert.Equal(CertificateProblem.NotAllowed, Check(new Request("CN=x") { Names = [Host], Mails = ["a@example.org"] }.Sign(ofMail), ofMail));
    }

    [Fact]
    public void ARingOfAuthoritiesEnds()
    {
        // Each signed by the next, all by the same names, and none by the root. It has to end, and soon.
        var keys = Enumerable.Range(0, 15).Select(i => Authority("CN=Ring").Sign(null)).ToList();
        var ring = new List<byte[]> { Server().Sign(keys[0]).Encoded };
        for (var i = 0; i < 15; i++)
            ring.Add(new Request("CN=Ring") { Key = keys[i].Key, IsAuthority = true }.Sign(keys[(i + 1) % 15]).Encoded);
        var began = DateTime.UtcNow;
        Assert.NotEqual(CertificateProblem.None, Check(ring));
        Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WhatIsNotDerIsRefused()
    {
        var good = Server().Sign(_root).Encoded;
        Assert.NotNull(Certificate.Read(good));
        Assert.Null(Certificate.Read([]));
        Assert.Null(Certificate.Read(good.AsSpan(0, good.Length - 1)));
        Assert.Null(Certificate.Read([.. good, 0]));
        Assert.Null(Certificate.Read(new byte[Certificate.MaxBytes + 1]));
        Assert.Equal(CertificateProblem.Malformed, Check([[1, 2, 3]]));
        Assert.Equal(CertificateProblem.Malformed, Check(new List<byte[]>()));
        // The same extension twice: which one would count?
        var twice = new X509Extension("1.2.3.4", [5, 0], false);
        var once = new Request("CN=x") { Names = [Host], More = [twice, new X509Extension("1.2.3.5", [5, 0], false)] }.Sign(_root).Encoded;
        Assert.NotNull(Certificate.Read(once));
        var at = once.AsSpan().IndexOf((byte[])[6, 3, 0x2A, 3, 5]);
        once[at + 4] = 4;
        Assert.Null(Certificate.Read(once));
    }

    [Theory]
    [InlineData("260228235959Z", true, "2026-02-28T23:59:59Z")]
    [InlineData("240229000000Z", true, "2024-02-29T00:00:00Z")]
    [InlineData("500101000000Z", true, "1950-01-01T00:00:00Z")]
    [InlineData("491231235959Z", true, "2049-12-31T23:59:59Z")]
    [InlineData("20500101000000Z", false, "2050-01-01T00:00:00Z")]
    [InlineData("99991231235959Z", false, "9999-12-31T23:59:59Z")]
    [InlineData("260229000000Z", true, null)]
    [InlineData("21000229000000Z", false, null)]
    [InlineData("261301000000Z", true, null)]
    [InlineData("260001000000Z", true, null)]
    [InlineData("260101240000Z", true, null)]
    [InlineData("260101006000Z", true, null)]
    [InlineData("2601010000Z", true, null)]
    [InlineData("260101000000+0100", true, null)]
    [InlineData("26010100000aZ", true, null)]
    public void TimesAreRead(string text, bool isShort, string? expected)
    {
        var reader = new DerReader([(byte)(isShort ? 0x17 : 0x18), (byte)text.Length, .. Encoding.ASCII.GetBytes(text)]);
        Assert.Equal(expected != null, reader.TryReadTime(out var seconds));
        if (expected != null)
            Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeSeconds(), seconds);
    }

    [Theory]
    [InlineData("0400")]                // right
    [InlineData("048100", false)]       // longer than it has to be
    [InlineData("04817F", false)]
    [InlineData("0480", false)]         // without an end
    [InlineData("0401", false)]
    [InlineData("1F0100", false)]
    [InlineData("0484000000010A", false)]
    [InlineData("04", false)]
    public void OnlyTheShortestLengthIsTaken(string hex, bool isRight = true) => Assert.Equal(isRight, new DerReader(Convert.FromHexString(hex)).TryReadAny(out _, out _, out _));

    [Fact]
    public void ARootListReadsPem()
    {
        var roots = new RootList();
        Assert.True(roots.AddPem("some words\n" + _root.Certificate.ExportCertificatePem() + "\nmore\n" + _middle.Certificate.ExportCertificatePem() + "\n"));
        Assert.Equal(2, roots.Count);
        Assert.False(new RootList().AddPem("nothing"));
        Assert.False(new RootList().AddPem("-----BEGIN CERTIFICATE-----\nAAAA"));
        Assert.False(new RootList().AddPem("-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----"));
        Assert.False(new RootList().Add(Server().Sign(_root).Encoded));
    }

    [Fact]
    public void DamagedCertificatesAreErrorsAndNeverExceptions()
    {
        using var constrained = new Request("CN=A")
        {
            IsAuthority = true, PathLength = 3,
            More = [TestAuthority.Constraints([(2, "example.org"u8.ToArray()), (7, [192, 0, 2, 0, 255, 255, 255, 0])], [(4, new X500DistinguishedName("CN=no").RawData)])],
        }.Sign(_root);
        byte[][] good = [new Request("CN=x") { Names = [Host, "*.example.org"], Addresses = ["192.0.2.1"], Mails = ["a@example.org"] }.Sign(constrained).Encoded, constrained.Encoded, _middle.Encoded];
        var roots = Roots(_root);
        var name = ServerName.FromName(Host)!;
        Parallel.For(0, 100_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, seed =>
        {
            var random = new Random(seed);
            var which = random.Next(good.Length);
            var damaged = Damage.Any(random, good[which]);
            _ = Certificate.Read(damaged);
            if (seed % 8 != 0)
                return;                                     // a whole chain takes longer
            var chain = good.ToList();
            chain[which] = damaged;
            if (which < 2 && !damaged.AsSpan().SequenceEqual(good[which]))
                Assert.NotEqual(CertificateProblem.None, CertificateChain.Check(chain, name, roots, s_now));
        });
    }

    private static Request Authority(string name) => new(name) { IsAuthority = true };

    private static Request Server() => new("CN=x") { Names = [Host] };

    // As an authority by another name.
    private static TestAuthority Named(TestAuthority of, string name)
    {
        Assert.Equal(name, of.Certificate.Subject);
        return of;
    }

    private static RootList Roots(params TestAuthority[] roots)
    {
        var list = new RootList();
        foreach (var each in roots)
            Assert.True(list.Add(each.Encoded));
        return list;
    }

    private CertificateProblem Check(TestAuthority server, params TestAuthority[] others) => Check(Host, server, others);

    private CertificateProblem Check(string name, TestAuthority server, params TestAuthority[] others) =>
        CertificateChain.Check([server.Encoded, .. others.Select(each => each.Encoded)], ServerName.FromName(name)!, Roots(_root), s_now);

    private CertificateProblem Check(List<byte[]> certificates, long? now = null) => CertificateChain.Check(certificates, ServerName.FromName(Host)!, Roots(_root), now ?? s_now);

    // .NET does not make these any more.
    private sealed class Sha1Signer(ECDsa key) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm) => [0x30, 9, 6, 7, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 4, 1];

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => key.SignData(data, HashAlgorithmName.SHA1, DSASignatureFormat.Rfc3279DerSequence);

        protected override PublicKey BuildPublicKey() => new(key);
    }

    private sealed class OneRoot(TrustedRoot root) : ITrustedRoots
    {
        public TrustedRoot? Find(byte[] subject, int index) => index == 0 ? root : null;
    }
}
