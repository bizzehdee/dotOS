#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    internal enum AmlFieldKind
    {
        Buffer,
        Region,
        Bank,
        Index,
    }

    /// <summary>
    /// A field: a run of bits in a region, behind a bank or index register, or in a buffer. It is read and written in units
    /// of <see cref="AccessBytes"/>, the first at <see cref="BaseByte"/>, with the field's first bit at <see cref="StartBit"/> of it.
    /// </summary>
    internal sealed class AmlField : AmlObject
    {
        public const byte AccessMask = 0x0F;
        public const byte UpdateMask = 0x60;
        public const byte UpdatePreserve = 0x00;
        public const byte UpdateOnes = 0x20;
        public const byte UpdateZeros = 0x40;

        private const int BitsPerByte = 8;

        public AmlField(AmlFieldKind kind, byte flags, ulong bitOffset, uint bits)
        {
            Kind = kind;
            Flags = flags;
            Bits = bits;
            // AnyAcc and BufferAcc access bytes; every buffer field does.
            AccessBytes = kind == AmlFieldKind.Buffer ? 1 : (flags & AccessMask) switch { 2 => 2, 3 => 4, 4 => 8, _ => 1 };
            BaseByte = bitOffset / BitsPerByte / (uint)AccessBytes * (uint)AccessBytes;
            StartBit = (int)(bitOffset - BaseByte * BitsPerByte);
        }

        public override AmlType Type => Kind == AmlFieldKind.Buffer ? AmlType.BufferField : AmlType.FieldUnit;

        public AmlFieldKind Kind { get; }

        public byte Flags { get; }

        public uint Bits { get; }

        public int AccessBytes { get; }

        public ulong BaseByte { get; }

        public int StartBit { get; }

        /// <summary>Made by <c>CreateField</c>, whose value is a buffer however short it is.</summary>
        public bool IsAlwaysBuffer { get; set; }

        public AmlBuffer? Buffer { get; set; }

        public AmlRegion? Region { get; set; }

        /// <summary>The bank or index register.</summary>
        public AmlField? Selector { get; set; }

        /// <summary>The value that selects a bank.</summary>
        public ulong Bank { get; set; }

        /// <summary>An index field's data register.</summary>
        public AmlField? Data { get; set; }

        public static bool IsAccess(byte flags) => (flags & AccessMask) <= 5;
    }
}
