namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>DWARF call frame instructions (DWARF 5, 6.4.2), encoded for tests.</summary>
public static class Cfa
{
    public const byte Rsp = 7;
    public const byte Rbp = 6;
    public const byte ReturnAddress = 16;

    public static byte[] DefCfa(byte register, ulong offset) => new ByteWriter().U8(0x0C).Uleb128(register).Uleb128(offset).ToArray();

    public static byte[] DefCfaOffset(ulong offset) => new ByteWriter().U8(0x0E).Uleb128(offset).ToArray();

    public static byte[] DefCfaRegister(byte register) => new ByteWriter().U8(0x0D).Uleb128(register).ToArray();

    public static byte[] DefCfaExpression() => [0x0F, 0x01, 0x9C];

    /// <summary>DW_CFA_offset: the register is saved at CFA + factor * data alignment.</summary>
    public static byte[] Offset(byte register, ulong factor) => new ByteWriter().U8((byte)(0x80 | register)).Uleb128(factor).ToArray();

    public static byte[] OffsetExtendedSf(ulong register, long factor) => new ByteWriter().U8(0x11).Uleb128(register).Sleb128(factor).ToArray();

    public static byte[] AdvanceLoc(byte delta) => [(byte)(0x40 | delta)];

    public static byte[] AdvanceLoc2(ushort delta) => new ByteWriter().U8(0x03).U16(delta).ToArray();

    public static byte[] Restore(byte register) => [(byte)(0xC0 | register)];

    public static byte[] Undefined(byte register) => new ByteWriter().U8(0x07).Uleb128(register).ToArray();

    public static byte[] RememberState() => [0x0A];

    public static byte[] RestoreState() => [0x0B];

    public static byte[] GnuArgsSize(ulong size) => new ByteWriter().U8(0x2E).Uleb128(size).ToArray();

    public static byte[] Nop() => [0x00];

    /// <summary>The x86-64 CIE's usual initial rules: CFA = rsp + 8, return address at CFA - 8.</summary>
    public static byte[] X64EntryRules() => [.. DefCfa(Rsp, 8), .. Offset(ReturnAddress, 1)];

    public static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();
}
