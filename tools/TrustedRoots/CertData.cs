using System.Globalization;
using System.Security.Cryptography;

namespace DotKernel.TrustedRoots;

/// <summary>An authority of Mozilla's list that is trusted for servers.</summary>
/// <param name="LastIssue">Certificates that begin after it are not to be believed; null for no such limit.</param>
internal sealed record Root(string Label, byte[] Certificate, DateTimeOffset? LastIssue);

/// <summary>
/// Reads NSS's certdata.txt (#93): objects of attributes, one on a line or, in octal, on several up to END. A certificate and what it is trusted for are two objects,
/// which belong together by issuer and serial number. Anything that is not as expected ends it: half a list would not be noticed.
/// </summary>
internal static class CertData
{
    // Fewer than this is no list of Mozilla's.
    public const int LeastRoots = 50;

    private const string Trusted = "CKT_NSS_TRUSTED_DELEGATOR";

    public static List<Root> Read(IEnumerable<string> lines, int least = LeastRoots)
    {
        var objects = Objects(lines);
        var trusts = new Dictionary<string, Dictionary<string, object>>();
        foreach (var each in objects.Where(each => Text(each, "CKA_CLASS") == "CKO_NSS_TRUST"))
        {
            if (!trusts.TryAdd(Key(each), each))
                throw new InvalidDataException("the trust in one certificate is there twice");
        }

        var roots = new List<Root>();
        foreach (var each in objects.Where(each => Text(each, "CKA_CLASS") == "CKO_CERTIFICATE"))
        {
            if (!trusts.TryGetValue(Key(each), out var trust))
                throw new InvalidDataException($"nothing says how far '{Text(each, "CKA_LABEL")}' is trusted");
            var certificate = Bytes(each, "CKA_VALUE");
            if (!SHA1.HashData(certificate).AsSpan().SequenceEqual(Bytes(trust, "CKA_CERT_SHA1_HASH")))
                throw new InvalidDataException($"'{Text(each, "CKA_LABEL")}' is not the certificate that is trusted");
            var level = Text(trust, "CKA_TRUST_SERVER_AUTH");
            if (level is not (Trusted or "CKT_NSS_MUST_VERIFY_TRUST" or "CKT_NSS_NOT_TRUSTED"))
                throw new InvalidDataException($"'{Text(each, "CKA_LABEL")}' is trusted in a way that is not known: {level}");
            if (level != Trusted)
                continue;
            roots.Add(new Root(Text(each, "CKA_LABEL"), certificate, LastIssue(each)));
        }

        if (roots.Count < least)
            throw new InvalidDataException($"only {roots.Count} authorities are trusted: that is not the whole list");
        return roots;
    }

    private static DateTimeOffset? LastIssue(Dictionary<string, object> certificate)
    {
        if (!certificate.TryGetValue("CKA_NSS_SERVER_DISTRUST_AFTER", out var value) || value is "CK_FALSE")
            return null;
        var text = value is byte[] bytes ? System.Text.Encoding.ASCII.GetString(bytes) : string.Empty;
        return DateTimeOffset.TryParseExact(text, "yyMMddHHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : throw new InvalidDataException($"'{Text(certificate, "CKA_LABEL")}' has a last date that cannot be read");
    }

    private static List<Dictionary<string, object>> Objects(IEnumerable<string> lines)
    {
        var objects = new List<Dictionary<string, object>>();
        var hasBegun = false;
        string? name = null;                                // of an attribute whose octal lines follow
        var octal = new List<byte>();
        foreach (var line in lines)
        {
            if (name != null)
            {
                if (line == "END")
                {
                    Add(name, octal.ToArray());
                    name = null;
                    octal.Clear();
                    continue;
                }

                for (var i = 0; i < line.Length; i += 4)
                {
                    if (i + 4 > line.Length || line[i] != '\\' || line[i + 1] is < '0' or > '3' || line[i + 2] is < '0' or > '7' || line[i + 3] is < '0' or > '7')
                        throw new InvalidDataException($"'{line}' is not octal");
                    octal.Add((byte)(((line[i + 1] - '0') << 6) | ((line[i + 2] - '0') << 3) | (line[i + 3] - '0')));
                }

                continue;
            }

            if (line.Length == 0 || line[0] == '#')
                continue;
            if (!hasBegun)
            {
                hasBegun = line == "BEGINDATA";
                continue;
            }

            var parts = line.Split(' ', 3);
            if (parts[0] == "CKA_CLASS")
                objects.Add([]);
            if (parts.Length == 2 && parts[1] == "MULTILINE_OCTAL")
                name = parts[0];
            else if (parts.Length == 3)
                Add(parts[0], parts[2].Trim('"'));
            else
                throw new InvalidDataException($"'{line}' is no attribute");
        }

        if (name != null)
            throw new InvalidDataException(name + " does not end");
        return objects;

        void Add(string attribute, object value)
        {
            if (objects.Count == 0 || !objects[^1].TryAdd(attribute, value))
                throw new InvalidDataException(attribute + " is in no object, or twice in one");
        }
    }

    private static string Key(Dictionary<string, object> of) => Convert.ToHexString(Bytes(of, "CKA_ISSUER")) + "/" + Convert.ToHexString(Bytes(of, "CKA_SERIAL_NUMBER"));

    private static string Text(Dictionary<string, object> of, string attribute) =>
        of.TryGetValue(attribute, out var value) && value is string text ? text : throw new InvalidDataException("an object has no " + attribute);

    private static byte[] Bytes(Dictionary<string, object> of, string attribute) =>
        of.TryGetValue(attribute, out var value) && value is byte[] bytes ? bytes : throw new InvalidDataException("an object has no " + attribute);
}
