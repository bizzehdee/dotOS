using System.Text;
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>Assembles AML (#62): each method gives the bytes of one term, named as in ASL.</summary>
internal static class Asl
{
    public static readonly byte[] None = [0x00];
    public static readonly byte[] Zero = [0x00];
    public static readonly byte[] One = [0x01];
    public static readonly byte[] Ones = [0xFF];
    public static readonly byte[] Debug = [0x5B, 0x31];

    public static byte[] Local(int index) => [(byte)(AmlOp.Local0 + index)];

    public static byte[] Arg(int index) => [(byte)(AmlOp.Arg0 + index)];

    public static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

    public static byte[] Op(int opcode, params byte[][] parts) =>
        Join([opcode >= 0x100 ? [0x5B, (byte)opcode] : [(byte)opcode], .. parts]);

    public static byte[] Int(ulong value) => value switch
    {
        0 => Zero,
        1 => One,
        <= byte.MaxValue => [0x0A, (byte)value],
        <= ushort.MaxValue => [0x0B, .. BitConverter.GetBytes((ushort)value)],
        <= uint.MaxValue => [0x0C, .. BitConverter.GetBytes((uint)value)],
        _ => [0x0E, .. BitConverter.GetBytes(value)],
    };

    public static byte[] Str(string text) => [0x0D, .. Encoding.Latin1.GetBytes(text), 0];

    public static byte[] Bytes(params byte[] data) => Block(AmlOp.Buffer, Int((ulong)data.Length), data);

    public static byte[] Sized(int length, params byte[] data) => Block(AmlOp.Buffer, Int((ulong)length), data);

    public static byte[] Package(params byte[][] elements) => Block(AmlOp.Package, [(byte)elements.Length], Join(elements));

    /// <summary>A name string, from text such as <c>\_SB.PCI0</c>.</summary>
    public static byte[] N(string path)
    {
        var bytes = new List<byte>();
        var rest = path;
        while (rest.Length > 0 && rest[0] is '\\' or '^' && rest.Length > 0)
        {
            bytes.Add((byte)rest[0]);
            rest = rest[1..];
            if (rest.Length == 0)
                break;
        }

        var segments = rest.Length == 0 ? [] : rest.Split('.');
        if (segments.Length == 0)
            bytes.Add(0);
        else if (segments.Length == 2)
            bytes.Add(AmlOp.DualNamePrefix);
        else if (segments.Length > 2)
            bytes.AddRange([AmlOp.MultiNamePrefix, (byte)segments.Length]);
        foreach (var segment in segments)
            bytes.AddRange(Encoding.Latin1.GetBytes(segment.PadRight(4, '_')));
        return [.. bytes];
    }

    public static byte[] Length(int content)
    {
        for (var bytes = 1; ; bytes++)
        {
            var total = content + bytes;
            if (bytes == 1 && total <= 0x3F)
                return [(byte)total];
            if (bytes > 1 && total < 1 << (4 + 8 * (bytes - 1)))
                return [(byte)((bytes - 1) << 6 | total & 0x0F), .. Enumerable.Range(0, bytes - 1).Select(i => (byte)(total >> (4 + 8 * i)))];
        }
    }

    /// <summary>The bits of a field list's entry, in the same encoding but not counting itself.</summary>
    public static byte[] Bits(int bits) => bits <= 0x3F ? [(byte)bits] : [(byte)(0x40 | bits & 0x0F), (byte)(bits >> 4)];

    public static byte[] Block(int opcode, params byte[][] parts)
    {
        var content = Join(parts);
        return Op(opcode, Length(content.Length), content);
    }

    public static byte[] Named(string path, byte[] value) => Op(AmlOp.Name, N(path), value);

    public static byte[] Method(string path, int arguments, params byte[][] body) => Block(AmlOp.Method, N(path), [(byte)arguments], Join(body));

    public static byte[] Serialized(string path, int arguments, int level, params byte[][] body) =>
        Block(AmlOp.Method, N(path), [(byte)(level << 4 | 8 | arguments)], Join(body));

    public static byte[] Device(string path, params byte[][] body) => Block(AmlOp.Device, N(path), Join(body));

    public static byte[] Scope(string path, params byte[][] body) => Block(AmlOp.Scope, N(path), Join(body));

    public static byte[] Return(byte[] value) => Op(AmlOp.Return, value);

    public static byte[] Store(byte[] value, byte[] target) => Op(AmlOp.Store, value, target);

    public static byte[] If(byte[] condition, params byte[][] body) => Block(AmlOp.If, condition, Join(body));

    public static byte[] Else(params byte[][] body) => Block(AmlOp.Else, Join(body));

    public static byte[] While(byte[] condition, params byte[][] body) => Block(AmlOp.While, condition, Join(body));

    public static byte[] Region(string path, AmlSpace space, byte[] start, byte[] length) =>
        Op(AmlOp.OperationRegion, N(path), [(byte)space], start, length);

    public static byte[] Field(string region, byte flags, params byte[][] entries) => Block(AmlOp.Field, N(region), [flags], Join(entries));

    public static byte[] Entry(string name, int bits) => [.. Encoding.Latin1.GetBytes(name.PadRight(4, '_')), .. Bits(bits)];

    public static byte[] Skip(int bits) => [0x00, .. Bits(bits)];

    /// <summary>A whole table around <paramref name="body"/>, with its checksum.</summary>
    public static byte[] Table(string signature, byte revision, string oemTableId, params byte[][] body)
    {
        var code = Join(body);
        var table = new byte[AmlTables.HeaderBytes + code.Length];
        Encoding.Latin1.GetBytes(signature).CopyTo(table, 0);
        BitConverter.GetBytes((uint)table.Length).CopyTo(table, 4);
        table[8] = revision;
        Encoding.Latin1.GetBytes("DKTEST").CopyTo(table, 10);
        Encoding.Latin1.GetBytes(oemTableId.PadRight(8, '\0')).CopyTo(table, 16);
        code.CopyTo(table, AmlTables.HeaderBytes);
        Seal(table);
        return table;
    }

    public static byte[] Dsdt(params byte[][] body) => Table("DSDT", 2, "TESTDSDT", body);

    public static void Seal(byte[] table)
    {
        table[9] = 0;
        table[9] = (byte)-table.Sum(value => value);
    }
}
