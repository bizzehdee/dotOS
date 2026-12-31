using System.Buffers.Binary;
using System.Text;

namespace DotOS.Tools.Sign;

/// <summary>
/// Adds a Secure Boot certificate to an empty store of UEFI variables as edk2 keeps it, which is QEMU's (#106): as platform key, key
/// exchange key and allowed signer, with Secure Boot on. For test machines: on a real one its owner does this in the firmware's setup.
/// </summary>
public static class FirmwareVariables
{
    private const int StoreHeaderBytes = 28;
    private const int VariableHeaderBytes = 60;
    private const ushort VariableStart = 0x55AA;
    private const byte VariableAdded = 0x3F;

    // Non-volatile, for boot services, at run time, and with time-based authentication.
    private const uint Kept = 0x1 | 0x2;
    private const uint Authenticated = Kept | 0x4 | 0x20;

    private static readonly Guid AuthenticatedStore = new("aaf32c78-947b-439a-a180-2e144ec37792");
    private static readonly Guid GlobalVariable = new("8be4df61-93ca-11d2-aa0d-00e098032b8c");
    private static readonly Guid ImageSecurityDatabase = new("d719b2cb-3d3a-4596-a3bc-dad00e67656f");
    private static readonly Guid SecureBootEnable = new("f0a30bc7-af08-4556-99c4-001009c93a44");
    private static readonly Guid X509Certificate = new("a5c059a1-94e4-4aa7-87b5-ab155c2bf072");
    private static readonly Guid Owner = new("6b1f6f4e-0d5c-4b7e-9a52-6f1d0a1f5b0e");       // ours: only a label

    public static byte[] WithCertificate(byte[] store, byte[] certificate)
    {
        var result = (byte[])store.Clone();
        // The firmware volume's header says how long it is; the variables' own header comes next.
        var start = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(48));
        if (start > result.Length - StoreHeaderBytes || new Guid(result.AsSpan(start, 16)) != AuthenticatedStore)
            throw new InvalidDataException("not a store of variables with Secure Boot");
        var end = start + BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(start + 16));
        var next = start + StoreHeaderBytes;
        while (next <= end - VariableHeaderBytes && BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(next)) == VariableStart)
        {
            next += VariableHeaderBytes + BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(next + 36)) + BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(next + 40));
            next = (next + 3) & ~3;
        }

        var list = SignatureList(certificate);
        next = Add(result, next, end, "PK", GlobalVariable, Authenticated, list);
        next = Add(result, next, end, "KEK", GlobalVariable, Authenticated, list);
        next = Add(result, next, end, "db", ImageSecurityDatabase, Authenticated, list);
        Add(result, next, end, "SecureBootEnable", SecureBootEnable, Kept, [1]);
        return result;
    }

    private static int Add(byte[] store, int at, int end, string name, Guid vendor, uint attributes, byte[] data)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        var bytes = VariableHeaderBytes + nameBytes.Length + data.Length;
        if (at + bytes > end || store.AsSpan(at, bytes).ContainsAnyExcept((byte)0xFF))
            throw new InvalidDataException("no room for the variables");
        var header = store.AsSpan(at, VariableHeaderBytes);
        header.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(header, VariableStart);
        header[2] = VariableAdded;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], attributes);
        if ((attributes & 0x20) != 0)
        {
            // When it was signed. Any later change has to be newer.
            BinaryPrimitives.WriteUInt16LittleEndian(header[16..], 2026);
            header[18] = 1;
            header[19] = 1;
        }

        BinaryPrimitives.WriteInt32LittleEndian(header[36..], nameBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], data.Length);
        vendor.TryWriteBytes(header[44..]);
        nameBytes.CopyTo(store, at + VariableHeaderBytes);
        data.CopyTo(store, at + VariableHeaderBytes + nameBytes.Length);
        return (at + bytes + 3) & ~3;
    }

    // EFI_SIGNATURE_LIST with one certificate.
    private static byte[] SignatureList(byte[] certificate)
    {
        var list = new byte[28 + 16 + certificate.Length];
        X509Certificate.TryWriteBytes(list);
        BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(16), list.Length);
        BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(24), 16 + certificate.Length);
        Owner.TryWriteBytes(list.AsSpan(28));
        certificate.CopyTo(list, 44);
        return list;
    }
}
