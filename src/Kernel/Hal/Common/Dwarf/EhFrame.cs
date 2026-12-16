namespace DotKernel.Hal.Dwarf
{
    // Finds the FDE that covers a code address in an .eh_frame section (LSB 5.0, "Exception Frames").
    // Every record is bounds-checked against the section, and the walk moves forward on every step,
    // so a corrupt section ends the search instead of faulting or looping. Pure: compiled into the
    // kernel and into tests/Host.
    internal readonly unsafe struct EhFrame
    {
        private const uint ExtendedLengthMarker = 0xFFFF_FFFF;
        private const int MaxAugmentationLength = 8;

        private readonly byte* _start;
        private readonly byte* _end;

        public EhFrame(byte* start, byte* end)
        {
            _start = start;
            _end = end;
        }

        public bool TryFind(ulong pc, out FrameDescription description)
        {
            description = default;
            var position = _start;
            while (position < _end)
            {
                if (!TryReadRecord(position, out var content, out var recordEnd))
                    return false;
                if (content == null)
                    return false;   // the zero terminator

                var reader = new DwarfReader(content, recordEnd);
                var idField = reader.Position;
                if (!reader.TryReadU32(out var id))
                    return false;

                if (id != 0)
                {
                    // An FDE: id is the distance back from this field to its CIE.
                    if (id > (ulong)(idField - _start))
                        return false;
                    if (!TryParseFde(ref reader, idField - id, out var candidate))
                        return false;
                    if (pc >= candidate.PcBegin && pc < candidate.PcEnd)
                    {
                        description = candidate;
                        return true;
                    }
                }

                position = recordEnd;
            }

            return false;
        }

        // Reads a record's length. content is where the record's body starts (null for the terminator)
        // and recordEnd is one past its last byte; both lie inside the section.
        private bool TryReadRecord(byte* position, out byte* content, out byte* recordEnd)
        {
            content = null;
            recordEnd = null;
            var reader = new DwarfReader(position, _end);
            if (!reader.TryReadU32(out var length32))
                return false;
            if (length32 == 0)
            {
                recordEnd = reader.Position;
                return true;
            }

            ulong length = length32;
            if (length32 == ExtendedLengthMarker && !reader.TryReadU64(out length))
                return false;
            if (length < sizeof(uint) || length > reader.Remaining)
                return false;

            content = reader.Position;
            recordEnd = content + length;
            return true;
        }

        private bool TryParseFde(ref DwarfReader reader, byte* cie, out FrameDescription description)
        {
            description = default;
            if (!TryParseCie(cie, ref description, out var hasAugmentationData))
                return false;
            if ((description.PointerEncoding & DwarfReader.EncodingIndirect) != 0)
                return false;
            if (!reader.TryReadEncoded(description.PointerEncoding, out var pcBegin))
                return false;
            if (!reader.TryReadEncodedValue(description.PointerEncoding, out var pcRange))
                return false;
            // ~pcBegin is the room left above pcBegin (the kernel's corlib has no ulong.MaxValue).
            if (pcRange > ~pcBegin)
                return false;
            if (hasAugmentationData)
            {
                if (!reader.TryReadUleb128(out var augmentationLength) || !reader.TrySkip(augmentationLength))
                    return false;
            }

            description.PcBegin = pcBegin;
            description.PcEnd = pcBegin + pcRange;
            description.Instructions = reader.Position;
            description.InstructionsEnd = reader.End;
            return true;
        }

        private bool TryParseCie(byte* cie, ref FrameDescription description, out bool hasAugmentationData)
        {
            hasAugmentationData = false;
            if (cie < _start || cie >= _end)
                return false;
            if (!TryReadRecord(cie, out var content, out var recordEnd) || content == null)
                return false;

            var reader = new DwarfReader(content, recordEnd);
            if (!reader.TryReadU32(out var id) || id != 0)
                return false;
            if (!reader.TryReadU8(out var version) || (version != 1 && version != 3))
                return false;

            // The augmentation string: at most a few letters, each handled below.
            var augmentation = reader.Position;
            var augmentationLength = 0;
            while (true)
            {
                if (!reader.TryReadU8(out var c))
                    return false;
                if (c == 0)
                    break;
                if (++augmentationLength > MaxAugmentationLength)
                    return false;
            }

            if (!reader.TryReadUleb128(out description.CodeAlignment))
                return false;
            if (!reader.TryReadSleb128(out description.DataAlignment))
                return false;
            if (version == 1)
            {
                if (!reader.TryReadU8(out var register))
                    return false;
                description.ReturnAddressRegister = register;
            }
            else if (!reader.TryReadUleb128(out description.ReturnAddressRegister))
            {
                return false;
            }

            description.PointerEncoding = 0;    // absptr when the CIE has no 'R'
            if (augmentationLength > 0)
            {
                // Without 'z' first, the augmentation's data cannot be skipped safely.
                if (augmentation[0] != (byte)'z')
                    return false;
                hasAugmentationData = true;
                if (!reader.TryReadUleb128(out var dataLength) || dataLength > reader.Remaining)
                    return false;
                var dataEnd = reader.Position + dataLength;
                var data = new DwarfReader(reader.Position, dataEnd);
                for (var i = 1; i < augmentationLength; i++)
                {
                    switch (augmentation[i])
                    {
                        case (byte)'R':
                            if (!data.TryReadU8(out description.PointerEncoding))
                                return false;
                            break;
                        case (byte)'L':
                            if (!data.TryReadU8(out _))
                                return false;
                            break;
                        case (byte)'P':
                            if (!data.TryReadU8(out var personalityEncoding))
                                return false;
                            if (!data.TryReadEncoded((byte)(personalityEncoding & ~DwarfReader.EncodingIndirect), out _))
                                return false;
                            break;
                        case (byte)'S':
                            description.IsSignalFrame = true;
                            break;
                        default:
                            // 'z' gives the data's length, so an unknown letter ends the parsing safely.
                            i = augmentationLength;
                            break;
                    }
                }

                reader = new DwarfReader(dataEnd, recordEnd);
            }

            description.InitialInstructions = reader.Position;
            description.InitialInstructionsEnd = recordEnd;
            return true;
        }
    }
}
