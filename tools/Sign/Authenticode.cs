using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DotOS.Tools.Sign;

/// <summary>
/// Signs an EFI program as UEFI's Secure Boot checks it (#106): Authenticode, a PKCS #7 signature over the SHA-256 of the file without
/// its checksum and its signatures, in the attribute certificate table at its end.
/// </summary>
public static class Authenticode
{
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    private const string Rsa = "1.2.840.113549.1.1.1";
    private const string SignedData = "1.2.840.113549.1.7.2";
    private const string ContentType = "1.2.840.113549.1.9.3";
    private const string MessageDigest = "1.2.840.113549.1.9.4";
    private const string IndirectData = "1.3.6.1.4.1.311.2.1.4";
    private const string PeImageData = "1.3.6.1.4.1.311.2.1.15";

    private const int SecurityDirectory = 4;
    private const int CertificateHeaderBytes = 8;

    /// <summary>The signed file. <paramref name="image"/> is a PE32+ file without a signature.</summary>
    public static byte[] Sign(byte[] image, X509Certificate2 certificate, RSA key)
    {
        // The table begins on 8 bytes, and the padding before it is hashed.
        var file = new byte[(image.Length + 7) & ~7];
        image.CopyTo(file, 0);
        var (checksum, directory) = Locate(file);
        if (BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(directory)) != 0)
            throw new InvalidDataException("the file has a signature already");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(file, 0, checksum);
        hash.AppendData(file, checksum + 4, directory - checksum - 4);
        hash.AppendData(file, directory + 8, file.Length - directory - 8);

        var signature = SignatureOver(hash.GetHashAndReset(), certificate, key);
        var table = new byte[(CertificateHeaderBytes + signature.Length + 7) & ~7];
        BinaryPrimitives.WriteInt32LittleEndian(table, table.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(4), 0x0200);      // WIN_CERT_REVISION_2_0
        BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(6), 0x0002);      // WIN_CERT_TYPE_PKCS_SIGNED_DATA
        signature.CopyTo(table, CertificateHeaderBytes);

        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(directory), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(directory + 4), table.Length);
        return [.. file, .. table];
    }

    // Where the checksum and the security directory's entry are. The firmware hashes the headers and then each section, so a file with
    // anything between them would have another hash there than here.
    private static (int Checksum, int Directory) Locate(byte[] file)
    {
        var header = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(0x3C));
        if (header < 0 || header > file.Length - 264 || BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(header)) != 0x0000_4550)
            throw new InvalidDataException("not a PE file");
        var optional = header + 24;
        if (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(optional)) != 0x20B)
            throw new InvalidDataException("not a PE32+ file");

        int sections = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(header + 6));
        var table = optional + BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(header + 20));
        var ranges = new List<(uint Start, uint Bytes)>();
        for (var i = 0; i < sections; i++)
        {
            var section = file.AsSpan(table + i * 40, 40);
            var bytes = BinaryPrimitives.ReadUInt32LittleEndian(section[16..]);
            if (bytes != 0)
                ranges.Add((BinaryPrimitives.ReadUInt32LittleEndian(section[20..]), bytes));
        }

        var end = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(optional + 60));
        foreach (var (start, bytes) in ranges.OrderBy(range => range.Start))
        {
            if (start != end)
                throw new InvalidDataException("the file's sections do not follow each other");
            end += bytes;
        }

        return (optional + 64, optional + 112 + SecurityDirectory * 8);
    }

    private static byte[] SignatureOver(byte[] imageHash, X509Certificate2 certificate, RSA key)
    {
        var content = new AsnWriter(AsnEncodingRules.DER);
        using (content.PushSequence())
        {
            using (content.PushSequence())
            {
                content.WriteObjectIdentifier(PeImageData);
                using (content.PushSequence())
                {
                    content.WriteBitString([]);
                    using (content.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    using (content.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2)))
                        content.WriteCharacterString(UniversalTagNumber.BMPString, "", new Asn1Tag(TagClass.ContextSpecific, 0));
                }
            }

            using (content.PushSequence())
            {
                WriteAlgorithm(content, Sha256);
                content.WriteOctetString(imageHash);
            }
        }

        var encoded = content.Encode();
        // The digest is of what is inside the outermost sequence (PKCS #7 v1.5).
        var inside = new AsnReader(encoded, AsnEncodingRules.DER).PeekContentBytes();
        var attributes = Attributes(SHA256.HashData(inside.Span), new Asn1Tag(UniversalTagNumber.SetOf));
        var signature = key.SignData(attributes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedData);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                    WriteAlgorithm(writer, Sha256);
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(IndirectData);
                    using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                        writer.WriteEncodedValue(encoded);
                }

                using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    writer.WriteEncodedValue(certificate.RawData);
                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        writer.WriteInteger(certificate.SerialNumberBytes.Span);
                    }

                    WriteAlgorithm(writer, Sha256);
                    // The same bytes that were signed, but for the tag.
                    writer.WriteEncodedValue(Attributes(SHA256.HashData(inside.Span), new Asn1Tag(TagClass.ContextSpecific, 0)));
                    WriteAlgorithm(writer, Rsa);
                    writer.WriteOctetString(signature);
                }
            }
        }

        return writer.Encode();
    }

    private static byte[] Attributes(byte[] digest, Asn1Tag tag)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSetOf(tag))
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(ContentType);
                using (writer.PushSetOf())
                    writer.WriteObjectIdentifier(IndirectData);
            }

            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(MessageDigest);
                using (writer.PushSetOf())
                    writer.WriteOctetString(digest);
            }
        }

        return writer.Encode();
    }

    private static void WriteAlgorithm(AsnWriter writer, string algorithm)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(algorithm);
            writer.WriteNull();
        }
    }
}
