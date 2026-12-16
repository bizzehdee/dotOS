namespace DotKernel.Hal.Dwarf
{
    // Reads the encodings .eh_frame uses from a byte range, refusing to read past its end. Every read
    // reports failure instead of throwing, so a corrupt section cannot fault the code reading it.
    // Pure: compiled into the kernel and into tests/Host.
    internal unsafe struct DwarfReader
    {
        // DW_EH_PE_* (LSB 5.0, "DWARF Exception Header Encoding").
        public const byte EncodingOmit = 0xFF;
        public const byte EncodingIndirect = 0x80;
        private const byte FormatMask = 0x0F;
        private const byte ApplicationMask = 0x70;
        private const byte FormatAbsolute = 0x00;
        private const byte FormatUleb128 = 0x01;
        private const byte FormatUdata2 = 0x02;
        private const byte FormatUdata4 = 0x03;
        private const byte FormatUdata8 = 0x04;
        private const byte FormatSleb128 = 0x09;
        private const byte FormatSdata2 = 0x0A;
        private const byte FormatSdata4 = 0x0B;
        private const byte FormatSdata8 = 0x0C;
        private const byte ApplicationNone = 0x00;
        private const byte ApplicationPcRelative = 0x10;

        // A 64-bit value needs at most ten 7-bit groups.
        private const int MaxLeb128Bytes = 10;

        private readonly byte* _end;

        public DwarfReader(byte* position, byte* end)
        {
            Position = position;
            _end = end;
        }

        public byte* Position { get; private set; }

        public byte* End => _end;

        public bool AtEnd => Position >= _end;

        // Bytes left to read.
        public ulong Remaining => Position < _end ? (ulong)(_end - Position) : 0;

        public bool TrySkip(ulong count)
        {
            if (count > Remaining)
                return false;
            Position += count;
            return true;
        }

        public bool TryReadU8(out byte value)
        {
            value = 0;
            if (Remaining < 1)
                return false;
            value = *Position;
            Position++;
            return true;
        }

        public bool TryReadU16(out ushort value)
        {
            value = 0;
            if (Remaining < 2)
                return false;
            value = (ushort)(Position[0] | (Position[1] << 8));
            Position += 2;
            return true;
        }

        public bool TryReadU32(out uint value)
        {
            value = 0;
            if (Remaining < 4)
                return false;
            value = Position[0] | ((uint)Position[1] << 8) | ((uint)Position[2] << 16) | ((uint)Position[3] << 24);
            Position += 4;
            return true;
        }

        public bool TryReadU64(out ulong value)
        {
            value = 0;
            if (!TryReadU32(out var low) || !TryReadU32(out var high))
                return false;
            value = low | ((ulong)high << 32);
            return true;
        }

        public bool TryReadUleb128(out ulong value)
        {
            value = 0;
            for (var i = 0; i < MaxLeb128Bytes; i++)
            {
                if (!TryReadU8(out var b))
                    return false;
                value |= (ulong)(b & 0x7F) << (7 * i);
                if ((b & 0x80) == 0)
                    return true;
            }

            return false;
        }

        public bool TryReadSleb128(out long value)
        {
            value = 0;
            var shift = 0;
            for (var i = 0; i < MaxLeb128Bytes; i++)
            {
                if (!TryReadU8(out var b))
                    return false;
                value |= (long)(b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) == 0)
                {
                    if (shift < 64 && (b & 0x40) != 0)
                        value |= -1L << shift;
                    return true;
                }
            }

            return false;
        }

        // Reads a pointer in `encoding`. pcrel is relative to the address of the field itself. The
        // indirect bit is left to the caller; any application other than none or pcrel fails.
        public bool TryReadEncoded(byte encoding, out ulong value)
        {
            value = 0;
            if (encoding == EncodingOmit)
                return false;

            var fieldAddress = (ulong)Position;
            ulong raw;
            switch (encoding & FormatMask)
            {
                case FormatAbsolute:
                case FormatUdata8:
                case FormatSdata8:
                    if (!TryReadU64(out raw))
                        return false;
                    break;
                case FormatUdata4:
                    if (!TryReadU32(out var u32))
                        return false;
                    raw = u32;
                    break;
                case FormatSdata4:
                    if (!TryReadU32(out var s32))
                        return false;
                    raw = (ulong)(long)(int)s32;
                    break;
                case FormatUdata2:
                    if (!TryReadU16(out var u16))
                        return false;
                    raw = u16;
                    break;
                case FormatSdata2:
                    if (!TryReadU16(out var s16))
                        return false;
                    raw = (ulong)(long)(short)s16;
                    break;
                case FormatUleb128:
                    if (!TryReadUleb128(out raw))
                        return false;
                    break;
                case FormatSleb128:
                    if (!TryReadSleb128(out var sleb))
                        return false;
                    raw = (ulong)sleb;
                    break;
                default:
                    return false;
            }

            switch (encoding & ApplicationMask)
            {
                case ApplicationNone:
                    value = raw;
                    return true;
                case ApplicationPcRelative:
                    value = fieldAddress + raw;
                    return true;
                default:
                    return false;
            }
        }

        // Reads a value in `encoding`'s format only, ignoring its application: the FDE's address range.
        public bool TryReadEncodedValue(byte encoding, out ulong value) =>
            TryReadEncoded((byte)(encoding & FormatMask), out value);
    }
}
