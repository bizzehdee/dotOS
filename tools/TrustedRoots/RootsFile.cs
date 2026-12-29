using System.Buffers.Binary;

namespace DotKernel.TrustedRoots;

/// <summary>
/// The list in the initrd, which the Package subsystem reads (<c>TrustStore</c>, #93): "DKROOTS1", how many, then for each the last time from which a certificate under
/// it may begin (seconds since 1970, the largest number for no limit), its length and its certificate. Numbers are little-endian.
/// </summary>
internal static class RootsFile
{
    public static byte[] Write(IReadOnlyList<Root> roots)
    {
        using var file = new MemoryStream();
        file.Write("DKROOTS1"u8);
        Span<byte> number = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)roots.Count);
        file.Write(number[..4]);
        foreach (var root in roots)
        {
            BinaryPrimitives.WriteInt64LittleEndian(number, root.LastIssue?.ToUnixTimeSeconds() ?? long.MaxValue);
            file.Write(number);
            BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)root.Certificate.Length);
            file.Write(number[..4]);
            file.Write(root.Certificate);
        }

        return file.ToArray();
    }
}
