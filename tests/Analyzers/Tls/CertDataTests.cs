using System.Security.Cryptography;
using System.Text;
using DotKernel.Tls;
using DotKernel.TrustedRoots;
using Xunit;

namespace DotKernel.Tests.Analyzers.Tls;

/// <summary>Reading Mozilla's list (#93): a list that is not right in every part is refused, as half of one would not be noticed.</summary>
public sealed class CertDataTests : IDisposable
{
    private readonly TestAuthority _good = TestAuthority.Root("CN=Good");
    private readonly TestAuthority _ending = TestAuthority.Root("CN=Ending");
    private readonly TestAuthority _mail = TestAuthority.Root("CN=Mail");

    public void Dispose()
    {
        _good.Dispose();
        _ending.Dispose();
        _mail.Dispose();
    }

    [Fact]
    public void ThoseForServersAreTakenWithTheirLastDate()
    {
        var roots = Read(List());
        Assert.Equal(["Good", "Ending"], roots.Select(each => each.Label));
        Assert.Equal(_good.Encoded, roots[0].Certificate);
        Assert.Null(roots[0].LastIssue);
        Assert.Equal(new DateTimeOffset(2025, 4, 15, 23, 59, 59, TimeSpan.Zero), roots[1].LastIssue);
    }

    [Fact]
    public void AListThatIsNotRightIsRefused()
    {
        var good = List();
        foreach (var (from, to) in new[]
        {
            ("CKT_NSS_TRUSTED_DELEGATOR", "CKT_NSS_MUST_VERIFY_TRUST"),     // too few are left
            ("CKO_NSS_TRUST", "CKO_SOMETHING"),
            ("CKA_VALUE MULTILINE_OCTAL\n\\0", "CKA_VALUE MULTILINE_OCTAL\n\\9"),
            ("CKA_VALUE MULTILINE_OCTAL\n\\0", "CKA_VALUE MULTILINE_OCTAL\n\\1"),    // not the certificate that is trusted
            ("CKA_LABEL UTF8 \"Good\"", "CKA_LABEL"),
            ("BEGINDATA\n", ""),
        })
        {
            Assert.Contains(from, good, StringComparison.Ordinal);
            Assert.Throws<InvalidDataException>(() => Read(good.Replace(from, to, StringComparison.Ordinal)));
        }

        Assert.Throws<InvalidDataException>(() => Read(good[..^10]));
        Assert.Throws<InvalidDataException>(() => CertData.Read(good.Split('\n')));      // three are not Mozilla's list
    }

    private static List<Root> Read(string text) => CertData.Read(text.Split('\n'), 2);

    private string List()
    {
        var text = new StringBuilder("# words\nCVS_ID \"x\"\nBEGINDATA\nCKA_CLASS CK_OBJECT_CLASS CKO_NSS_BUILTIN_ROOT_LIST\nCKA_LABEL UTF8 \"Mozilla Builtin Roots\"\n\n");
        Add(text, _good, "Good", "CK_BBOOL CK_FALSE", true);
        Add(text, _ending, "Ending", Octal("250415235959Z"u8), true);
        Add(text, _mail, "Mail", "CK_BBOOL CK_FALSE", false);
        return text.ToString();
    }

    private static void Add(StringBuilder to, TestAuthority root, string label, string lastIssue, bool isForServers)
    {
        var issuer = Octal(root.Certificate.IssuerName.RawData);
        var serial = Octal(root.Certificate.SerialNumberBytes.Span);
        to.Append($"# {label}\nCKA_CLASS CK_OBJECT_CLASS CKO_CERTIFICATE\nCKA_LABEL UTF8 \"{label}\"\nCKA_ISSUER {issuer}\nCKA_SERIAL_NUMBER {serial}\nCKA_VALUE {Octal(root.Encoded)}\n");
        to.Append($"CKA_NSS_SERVER_DISTRUST_AFTER {lastIssue}\n\nCKA_CLASS CK_OBJECT_CLASS CKO_NSS_TRUST\nCKA_LABEL UTF8 \"{label}\"\n");
        to.Append($"CKA_CERT_SHA1_HASH {Octal(SHA1.HashData(root.Encoded))}\nCKA_ISSUER {issuer}\nCKA_SERIAL_NUMBER {serial}\n");
        to.Append($"CKA_TRUST_SERVER_AUTH CK_TRUST {(isForServers ? "CKT_NSS_TRUSTED_DELEGATOR" : "CKT_NSS_MUST_VERIFY_TRUST")}\n\n");
    }

    private static string Octal(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder("MULTILINE_OCTAL\n");
        for (var i = 0; i < bytes.Length; i++)
            text.Append('\\').Append(Convert.ToString(bytes[i], 8).PadLeft(3, '0')).Append(i % 16 == 15 && i != bytes.Length - 1 ? "\n" : "");
        return text.Append("\nEND").ToString();
    }
}
