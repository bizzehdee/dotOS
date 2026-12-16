namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Writes .eh_frame records (LSB 5.0). FDE addresses are rendered when the section's final address is
/// known, so pc-relative encodings hold the right distances.
/// </summary>
public sealed class EhFrameBuilder
{
    public const byte Udata8 = 0x04;
    public const byte PcRelSdata4 = 0x1B;

    private readonly List<Action<ByteWriter, ulong>> _records = [];
    private readonly Dictionary<int, (byte Encoding, bool HasAugmentationData)> _cies = [];

    /// <summary>Adds a CIE and returns its handle for <see cref="AddFde"/>.</summary>
    public int AddCie(
        byte[] initialInstructions, string augmentation = "zR", byte pointerEncoding = Udata8,
        ulong codeAlignment = 1, long dataAlignment = -8, ulong returnAddressRegister = 16, byte version = 1,
        bool extendedLength = false)
    {
        var handle = _records.Count;
        _cies[handle] = (pointerEncoding, augmentation.StartsWith('z'));
        _records.Add((writer, _) =>
        {
            var body = new ByteWriter().U32(0).U8(version).Ascii(augmentation).U8(0)
                .Uleb128(codeAlignment).Sleb128(dataAlignment);
            if (version == 1)
                body.U8((byte)returnAddressRegister);
            else
                body.Uleb128(returnAddressRegister);
            if (augmentation.StartsWith('z'))
            {
                var data = new ByteWriter();
                foreach (var c in augmentation.Skip(1))
                {
                    if (c == 'R')
                        data.U8(pointerEncoding);
                    else if (c == 'L')
                        data.U8(PcRelSdata4);
                }

                body.Uleb128((ulong)data.Length).Bytes(data.ToArray());
            }

            body.Bytes(initialInstructions);
            WriteRecord(writer, body.ToArray(), extendedLength);
            CieOffsets[handle] = writer.Length - body.Length - (extendedLength ? 12 : 4);
        });
        return handle;
    }

    /// <summary>Adds an FDE covering [pcBegin, pcBegin + pcRange) under the CIE <paramref name="cie"/>.</summary>
    public void AddFde(
        int cie, ulong pcBegin, ulong pcRange, byte[] instructions, bool extendedLength = false,
        int? ciePointerOverride = null, byte[]? augmentationData = null)
    {
        _records.Add((writer, sectionAddress) =>
        {
            var (encoding, hasAugmentationData) = _cies[cie];
            var lengthSize = extendedLength ? 12 : 4;
            var idFieldOffset = writer.Length + lengthSize;
            var ciePointer = ciePointerOverride ?? idFieldOffset - CieOffsets[cie];
            var body = new ByteWriter().U32((uint)ciePointer);
            if (encoding == PcRelSdata4)
            {
                var fieldAddress = sectionAddress + (ulong)(idFieldOffset + 4);
                body.U32((uint)(int)(long)(pcBegin - fieldAddress)).U32((uint)pcRange);
            }
            else
            {
                body.U64(pcBegin).U64(pcRange);
            }

            if (hasAugmentationData)
            {
                var data = augmentationData ?? [];
                body.Uleb128((ulong)data.Length).Bytes(data);
            }
            body.Bytes(instructions);
            WriteRecord(writer, body.ToArray(), extendedLength);
        });
    }

    public void AddTerminator() => _records.Add((writer, _) => writer.U32(0));

    /// <summary>Adds bytes as they are, for malformed records.</summary>
    public void AddRaw(byte[] bytes) => _records.Add((writer, _) => writer.Bytes(bytes));

    public byte[] Build(ulong sectionAddress)
    {
        var writer = new ByteWriter();
        foreach (var record in _records)
            record(writer, sectionAddress);
        return writer.ToArray();
    }

    private Dictionary<int, int> CieOffsets { get; } = [];

    private static void WriteRecord(ByteWriter writer, byte[] body, bool extendedLength)
    {
        if (extendedLength)
            writer.U32(0xFFFF_FFFF).U64((ulong)body.Length);
        else
            writer.U32((uint)body.Length);
        writer.Bytes(body);
    }
}
