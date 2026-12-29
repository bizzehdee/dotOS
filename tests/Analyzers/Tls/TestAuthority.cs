using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DotKernel.Tests.Analyzers.Tls;

/// <summary>Makes certificates with .NET (#93), good ones and ones with exactly one thing wrong.</summary>
internal sealed class TestAuthority : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private TestAuthority(X509Certificate2 certificate, AsymmetricAlgorithm key)
    {
        Certificate = certificate;
        Key = key;
    }

    public X509Certificate2 Certificate { get; }

    public AsymmetricAlgorithm Key { get; }

    public byte[] Encoded => Certificate.RawData;

    public static TestAuthority Root(string name = "CN=Test Root", AsymmetricAlgorithm? key = null) => new Request(name) { Key = key, IsAuthority = true }.Sign(null);

    public void Dispose()
    {
        Certificate.Dispose();
        Key.Dispose();
    }

    public sealed class Request(string subject)
    {
        public AsymmetricAlgorithm? Key { get; init; }

        public bool IsAuthority { get; init; }

        public int? PathLength { get; init; }

        public DateTimeOffset From { get; init; } = Now.AddDays(-30);

        public DateTimeOffset Until { get; init; } = Now.AddDays(60);

        public string[] Names { get; init; } = [];

        public string[] Addresses { get; init; } = [];

        public string[] Mails { get; init; } = [];

        public string[] Uses { get; init; } = ["1.3.6.1.5.5.7.3.1"];

        public X509KeyUsageFlags? Usage { get; init; }

        public HashAlgorithmName Hash { get; init; } = HashAlgorithmName.SHA256;

        public RSASignaturePadding Padding { get; init; } = RSASignaturePadding.Pkcs1;

        public X509Extension[] More { get; init; } = [];

        /// <summary>Signs instead of the authority's key.</summary>
        public X509SignatureGenerator? By { get; init; }

        public bool HasBasicConstraints { get; init; } = true;

        /// <param name="by">Null for one that signs itself.</param>
        public TestAuthority Sign(TestAuthority? by)
        {
            var key = Key ?? ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var name = new X500DistinguishedName(subject);
            var request = key is RSA rsa ? new CertificateRequest(name, rsa, Hash, Padding) : new CertificateRequest(name, (ECDsa)key, Hash);
            if (HasBasicConstraints)
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(IsAuthority, PathLength != null, PathLength ?? 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(Usage ?? (IsAuthority ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature), true));
            if (!IsAuthority && Uses.Length != 0)
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([.. Uses.Select(each => new Oid(each))], false));
            if (Names.Length + Addresses.Length + Mails.Length != 0)
            {
                var names = new SubjectAlternativeNameBuilder();
                foreach (var each in Names)
                    names.AddDnsName(each);
                foreach (var each in Addresses)
                    names.AddIpAddress(IPAddress.Parse(each));
                foreach (var each in Mails)
                    names.AddEmailAddress(each);
                request.CertificateExtensions.Add(names.Build());
            }

            foreach (var each in More)
                request.CertificateExtensions.Add(each);
            var generator = By ?? ((by?.Key ?? key) is RSA signer ? X509SignatureGenerator.CreateForRSA(signer, Padding) : X509SignatureGenerator.CreateForECDsa((ECDsa)(by?.Key ?? key)));
            var made = request.Create(by?.Certificate.SubjectName ?? name, generator, From, Until, RandomNumberGenerator.GetBytes(8).Prepend((byte)1).ToArray());
            return new TestAuthority(made, key);
        }
    }

    /// <summary>NameConstraints, with subtrees of (tag, value).</summary>
    public static X509Extension Constraints((int Tag, byte[] Value)[] permitted, (int Tag, byte[] Value)[] excluded)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            foreach (var (list, tag) in new[] { (permitted, 0), (excluded, 1) })
            {
                if (list.Length == 0)
                    continue;
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, tag)))
                {
                    foreach (var (kind, value) in list)
                    {
                        using (writer.PushSequence())
                        {
                            if (kind == 4)
                            {
                                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
                                    writer.WriteEncodedValue(value);
                            }
                            else
                            {
                                writer.WriteOctetString(value, new Asn1Tag(TagClass.ContextSpecific, kind));
                            }
                        }
                    }
                }
            }
        }

        return new X509Extension("2.5.29.30", writer.Encode(), true);
    }
}
