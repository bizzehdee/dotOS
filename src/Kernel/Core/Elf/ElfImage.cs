using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Elf
{
    /// <summary>
    /// A static position-independent ELF64 executable, parsed and checked for the kernel's loader (#30; ELF gABI, and
    /// each architecture's psABI for relocations and TLS). Only what a static PIE built by build/build.sh holds is
    /// accepted: <c>ET_DYN</c> for this machine, loadable segments in order without sharing a page, none writable and
    /// executable, only <c>R_*_RELATIVE</c> relocations into writable segments, at most one TLS template, and no
    /// interpreter, needed library, text relocation or initialiser. Every offset, size and address in the file is
    /// checked against the file and against overflow before it is used. Pure: compiled into the kernel and into
    /// tests/Host.
    /// </summary>
    internal unsafe struct ElfImage
    {
        public const int MaxSegments = 8;
        public const int MaxNotes = 4;
        public const ulong PageBytes = 4096;

        /// <summary>The largest span of addresses an image may cover, from its first page to the end of its last.</summary>
        public const ulong MaxSpanBytes = 1UL << 30;

        private const ulong HeaderBytes = 64;
        private const ulong ProgramHeaderBytes = 56;
        private const int MaxProgramHeaders = 32;
        private const ulong RelaBytes = 24;
        private const ulong DynamicBytes = 16;
        private const ulong MaxDynamicEntries = 64;
        private const ulong NoteHeaderBytes = 12;

        private const uint PtLoad = 1;
        private const uint PtDynamic = 2;
        private const uint PtInterp = 3;
        private const uint PtNote = 4;
        private const uint PtPhdr = 6;
        private const uint PtTls = 7;
        private const uint PtGnuEhFrame = 0x6474_E550;
        private const uint PtGnuStack = 0x6474_E551;
        private const uint PtGnuRelro = 0x6474_E552;
        private const uint PtGnuProperty = 0x6474_E553;

        // Processor-specific (RISC-V ELF psABI): the ISA the image was built for, never loaded. Accepted only for
        // RISC-V, since the same value means something else, or nothing, elsewhere.
        private const uint PtRiscVAttributes = 0x7000_0003;
        private const ushort MachineRiscV = 243;

        private const uint FlagExecute = 1;
        private const uint FlagWrite = 2;

        // Dynamic tags (gABI "Dynamic Section").
        private const long DtNull = 0;
        private const long DtNeeded = 1;
        private const long DtPltRelSize = 2;
        private const long DtHash = 4;
        private const long DtStrTab = 5;
        private const long DtSymTab = 6;
        private const long DtRela = 7;
        private const long DtRelaSize = 8;
        private const long DtRelaEntry = 9;
        private const long DtStrSize = 10;
        private const long DtSymEntry = 11;
        private const long DtDebug = 21;
        private const long DtFlags = 30;
        private const long DtGnuHash = 0x6FFF_FEF5;
        private const long DtRelaCount = 0x6FFF_FFF9;
        private const long DtFlags1 = 0x6FFF_FFFB;
        private const ulong DfTextRel = 0x4;

        private fixed ulong _segmentVirtual[MaxSegments];
        private fixed ulong _segmentOffset[MaxSegments];
        private fixed ulong _segmentFileBytes[MaxSegments];
        private fixed ulong _segmentMemoryBytes[MaxSegments];
        private fixed uint _segmentFlags[MaxSegments];
        private fixed ulong _noteOffset[MaxNotes];
        private fixed ulong _noteBytes[MaxNotes];
        private int _noteCount;

        private byte* _file;
        private ulong _relaOffset;

        /// <summary>The entry point's address before the load base is added.</summary>
        public ulong Entry { get; private set; }

        public int SegmentCount { get; private set; }

        /// <summary>The first page's address and the end of the last segment's last page, before the load base.</summary>
        public ulong SpanStart { get; private set; }

        public ulong SpanEnd { get; private set; }

        public ulong RelocationCount { get; private set; }

        public bool HasTls { get; private set; }

        /// <summary>The TLS template: its initialised bytes' file offset and size, its size in memory, and its alignment.</summary>
        public ulong TlsFileOffset { get; private set; }

        public ulong TlsFileBytes { get; private set; }

        public ulong TlsMemoryBytes { get; private set; }

        public ulong TlsAlign { get; private set; }

        /// <summary>The range to map read-only once relocated (<c>PT_GNU_RELRO</c>), empty when there is none.</summary>
        public ulong RelroStart { get; private set; }

        public ulong RelroEnd { get; private set; }

        public ulong SegmentVirtual(int i) => _segmentVirtual[i];

        public ulong SegmentFileOffset(int i) => _segmentOffset[i];

        public ulong SegmentFileBytes(int i) => _segmentFileBytes[i];

        public ulong SegmentMemoryBytes(int i) => _segmentMemoryBytes[i];

        public bool SegmentWritable(int i) => (_segmentFlags[i] & FlagWrite) != 0;

        public bool SegmentExecutable(int i) => (_segmentFlags[i] & FlagExecute) != 0;

        /// <summary>Relocation <paramref name="i"/>: where (before the base) and the addend; both checked by <see cref="Parse"/>.</summary>
        public void Relocation(ulong i, out ulong offset, out ulong addend)
        {
            var entry = (ulong*)(_file + _relaOffset + i * RelaBytes);
            offset = entry[0];
            addend = entry[2];
        }

        /// <summary>
        /// The descriptor of the first note owned by <paramref name="owner"/> with <paramref name="type"/> in the image's
        /// <c>PT_NOTE</c> segments (gABI "Note Section": name and descriptor sizes, type, then each padded to 4 bytes). False
        /// when there is none, or when a note before it does not fit its segment.
        /// </summary>
        public bool TryFindNote(string owner, uint type, out byte* descriptor, out ulong descriptorBytes)
        {
            descriptor = null;
            descriptorBytes = 0;
            for (var n = 0; n < _noteCount; n++)
            {
                var position = _noteOffset[n];
                var end = position + _noteBytes[n];
                while (end - position >= NoteHeaderBytes)
                {
                    var nameBytes = (ulong)U32(_file, position);
                    var bytes = (ulong)U32(_file, position + 4);
                    var noteType = U32(_file, position + 8);
                    position += NoteHeaderBytes;
                    var namePadded = (nameBytes + 3) & ~3UL;
                    var bytesPadded = (bytes + 3) & ~3UL;
                    if (namePadded > end - position || bytesPadded > end - position - namePadded)
                        return false;
                    if (noteType == type && TextIs(_file + position, nameBytes, owner))
                    {
                        descriptor = _file + position + namePadded;
                        descriptorBytes = bytes;
                        return true;
                    }

                    position += namePadded + bytesPadded;
                }
            }

            return false;
        }

        /// <summary>Whether <paramref name="length"/> bytes at <paramref name="bytes"/> are <paramref name="text"/> (ASCII) and a terminating zero.</summary>
        public static bool TextIs(byte* bytes, ulong length, string text)
        {
            if (length != (ulong)text.Length + 1 || bytes[text.Length] != 0)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (bytes[i] != text[i])
                    return false;
            }

            return true;
        }

        public static ElfLoadError Parse(byte* file, ulong length, in ElfRules rules, out ElfImage image)
        {
            image = default;
            image._file = file;
            if (length < HeaderBytes)
                return ElfLoadError.TooSmall;

            // e_ident: magic, ELFCLASS64 (2), ELFDATA2LSB (1), EV_CURRENT (1).
            if (file[0] != 0x7F || file[1] != 'E' || file[2] != 'L' || file[3] != 'F' || file[4] != 2 || file[5] != 1 || file[6] != 1)
                return ElfLoadError.NotElf64LittleEndian;
            if (U16(file, 16) != 3)     // ET_DYN
                return ElfLoadError.NotPositionIndependent;
            if (U16(file, 18) != rules.Machine || U32(file, 20) != 1)
                return ElfLoadError.WrongMachine;
            var flags = U32(file, 48);
            if ((flags & rules.RequiredFlags) != rules.RequiredFlags || (flags & ~rules.AllowedFlags) != 0)
                return ElfLoadError.WrongFlags;

            var programHeaders = U64(file, 32);
            var entrySize = U16(file, 54);
            var count = U16(file, 56);
            if (entrySize != ProgramHeaderBytes || count == 0 || count > MaxProgramHeaders
                || programHeaders > length || (ulong)count * ProgramHeaderBytes > length - programHeaders)
                return ElfLoadError.BadProgramHeaders;
            image.Entry = U64(file, 24);

            ulong dynamicAddress = 0, dynamicBytes = 0;
            var hasDynamic = false;
            for (var i = 0; i < count; i++)
            {
                var header = file + programHeaders + (ulong)i * ProgramHeaderBytes;
                var type = U32(header, 0);
                var segmentFlags = U32(header, 4);
                var offset = U64(header, 8);
                var address = U64(header, 16);
                var fileBytes = U64(header, 32);
                var memoryBytes = U64(header, 40);
                var align = U64(header, 48);
                switch (type)
                {
                    case PtLoad:
                    {
                        var error = AddLoad(ref image, length, segmentFlags, offset, address, fileBytes, memoryBytes, align);
                        if (error != ElfLoadError.None)
                            return error;
                        break;
                    }

                    case PtDynamic:
                        if (hasDynamic)
                            return ElfLoadError.BadDynamic;
                        hasDynamic = true;
                        dynamicAddress = address;
                        dynamicBytes = fileBytes;
                        break;
                    case PtTls:
                        if (image.HasTls || memoryBytes < fileBytes || !InFile(offset, fileBytes, length)
                            || align == 0 || (align & (align - 1)) != 0 || align > PageBytes || memoryBytes > MaxSpanBytes)
                            return ElfLoadError.BadTls;
                        image.HasTls = true;
                        image.TlsFileOffset = offset;
                        image.TlsFileBytes = fileBytes;
                        image.TlsMemoryBytes = memoryBytes;
                        image.TlsAlign = align;
                        break;
                    case PtGnuRelro:
                        if (image.RelroEnd != 0 || memoryBytes == 0 || address + memoryBytes < address)
                            return ElfLoadError.BadRelro;
                        image.RelroStart = address;
                        image.RelroEnd = address + memoryBytes;
                        break;
                    case PtGnuStack:
                        if ((segmentFlags & FlagExecute) != 0)
                            return ElfLoadError.ExecutableStack;
                        break;
                    case PtInterp:
                        return ElfLoadError.NeedsInterpreter;
                    case PtNote:
                        // Kept for TryFindNote (#49): its bytes must lie in the file; their contents are checked when read.
                        if (!InFile(offset, fileBytes, length) || image._noteCount >= MaxNotes)
                            return ElfLoadError.BadNote;
                        image._noteOffset[image._noteCount] = offset;
                        image._noteBytes[image._noteCount] = fileBytes;
                        image._noteCount++;
                        break;
                    case PtPhdr:
                    case PtGnuEhFrame:
                    case PtGnuProperty:
                        break;
                    case PtRiscVAttributes when rules.Machine == MachineRiscV:
                        break;
                    default:
                        return ElfLoadError.UnsupportedSegment;
                }
            }

            if (image.SegmentCount == 0)
                return ElfLoadError.NoLoadableSegment;
            if (image.SpanEnd - image.SpanStart > MaxSpanBytes)
                return ElfLoadError.TooLarge;
            if (!image.InExecutableSegment(image.Entry))
                return ElfLoadError.EntryNotExecutable;
            if (image.RelroEnd != 0 && !image.Covered(image.RelroStart, image.RelroEnd - image.RelroStart))
                return ElfLoadError.BadRelro;
            if (image.HasTls && image.TlsFileBytes != 0 && !image.FileBacked(image.TlsFileOffset, image.TlsFileBytes))
                return ElfLoadError.BadTls;

            return hasDynamic ? image.ParseDynamic(dynamicAddress, dynamicBytes, rules) : ElfLoadError.None;
        }

        private static ElfLoadError AddLoad(ref ElfImage image, ulong length, uint flags, ulong offset, ulong address, ulong fileBytes, ulong memoryBytes, ulong align)
        {
            if (image.SegmentCount == MaxSegments)
                return ElfLoadError.TooManySegments;
            if ((flags & (FlagWrite | FlagExecute)) == (FlagWrite | FlagExecute))
                return ElfLoadError.WritableAndExecutable;
            if (memoryBytes < fileBytes || memoryBytes == 0 || !InFile(offset, fileBytes, length))
                return ElfLoadError.SegmentOutsideFile;
            if (align < PageBytes || (align & (align - 1)) != 0 || offset % PageBytes != address % PageBytes)
                return ElfLoadError.SegmentMisaligned;
            if (address > MaxSpanBytes || memoryBytes > MaxSpanBytes)
                return ElfLoadError.TooLarge;

            // In order, and no page shared with the segment before: pages carry one set of permissions.
            var first = address & ~(PageBytes - 1);
            var end = (address + memoryBytes + PageBytes - 1) & ~(PageBytes - 1);
            if (image.SegmentCount > 0 && first < image.SpanEnd)
                return ElfLoadError.SegmentsOverlap;
            if (image.SegmentCount == 0)
                image.SpanStart = first;
            image.SpanEnd = end;

            var i = image.SegmentCount++;
            image._segmentVirtual[i] = address;
            image._segmentOffset[i] = offset;
            image._segmentFileBytes[i] = fileBytes;
            image._segmentMemoryBytes[i] = memoryBytes;
            image._segmentFlags[i] = flags;
            return ElfLoadError.None;
        }

        private ElfLoadError ParseDynamic(ulong address, ulong bytes, in ElfRules rules)
        {
            if (bytes % DynamicBytes != 0 || bytes / DynamicBytes > MaxDynamicEntries || !TryFileOffset(address, bytes, out var offset))
                return ElfLoadError.BadDynamic;

            ulong rela = 0, relaBytes = 0, relaEntry = RelaBytes;
            var hasRela = false;
            var ended = false;
            for (ulong i = 0; i < bytes / DynamicBytes && !ended; i++)
            {
                var tag = (long)U64(_file, offset + i * DynamicBytes);
                var value = U64(_file, offset + i * DynamicBytes + 8);
                switch (tag)
                {
                    case DtNull:
                        ended = true;
                        break;
                    case DtRela:
                        rela = value;
                        hasRela = true;
                        break;
                    case DtRelaSize:
                        relaBytes = value;
                        break;
                    case DtRelaEntry:
                        relaEntry = value;
                        break;
                    case DtPltRelSize:
                        if (value != 0)
                            return ElfLoadError.UnsupportedRelocation;
                        break;
                    case DtFlags:
                        if ((value & DfTextRel) != 0)
                            return ElfLoadError.UnsupportedDynamicTag;
                        break;
                    case DtHash:
                    case DtStrTab:
                    case DtSymTab:
                    case DtStrSize:
                    case DtSymEntry:
                    case DtDebug:
                    case DtGnuHash:
                    case DtRelaCount:
                    case DtFlags1:
                        break;
                    case DtNeeded:
                    default:
                        return ElfLoadError.UnsupportedDynamicTag;
                }
            }

            if (!ended)
                return ElfLoadError.BadDynamic;
            if (!hasRela || relaBytes == 0)
                return ElfLoadError.None;
            if (relaEntry != RelaBytes || relaBytes % RelaBytes != 0 || !TryFileOffset(rela, relaBytes, out _relaOffset))
                return ElfLoadError.BadDynamic;

            RelocationCount = relaBytes / RelaBytes;
            for (ulong i = 0; i < RelocationCount; i++)
            {
                var entry = _relaOffset + i * RelaBytes;
                var target = U64(_file, entry);
                var info = U64(_file, entry + 8);
                if ((info & 0xFFFF_FFFF) != rules.RelativeRelocation || info >> 32 != 0)
                    return ElfLoadError.UnsupportedRelocation;
                if (target % 8 != 0 || !InWritableSegment(target, 8))
                    return ElfLoadError.RelocationOutsideWritable;
            }

            return ElfLoadError.None;
        }

        private bool InExecutableSegment(ulong address)
        {
            for (var i = 0; i < SegmentCount; i++)
            {
                if (SegmentExecutable(i) && address >= _segmentVirtual[i] && address - _segmentVirtual[i] < _segmentMemoryBytes[i])
                    return true;
            }

            return false;
        }

        private bool InWritableSegment(ulong address, ulong bytes)
        {
            for (var i = 0; i < SegmentCount; i++)
            {
                if (SegmentWritable(i) && Within(address, bytes, _segmentVirtual[i], _segmentMemoryBytes[i]))
                    return true;
            }

            return false;
        }

        // Whether [address, address + bytes) lies inside one loadable segment's memory.
        private bool Covered(ulong address, ulong bytes)
        {
            for (var i = 0; i < SegmentCount; i++)
            {
                if (Within(address, bytes, _segmentVirtual[i], _segmentMemoryBytes[i]))
                    return true;
            }

            return false;
        }

        // Whether file bytes [offset, offset + bytes) lie inside one loadable segment's file bytes.
        private bool FileBacked(ulong offset, ulong bytes)
        {
            for (var i = 0; i < SegmentCount; i++)
            {
                if (Within(offset, bytes, _segmentOffset[i], _segmentFileBytes[i]))
                    return true;
            }

            return false;
        }

        // The file offset of [address, address + bytes), which must lie inside one segment's file bytes.
        private bool TryFileOffset(ulong address, ulong bytes, out ulong offset)
        {
            for (var i = 0; i < SegmentCount; i++)
            {
                if (Within(address, bytes, _segmentVirtual[i], _segmentFileBytes[i]))
                {
                    offset = _segmentOffset[i] + (address - _segmentVirtual[i]);
                    return true;
                }
            }

            offset = 0;
            return false;
        }

        private static bool Within(ulong start, ulong bytes, ulong rangeStart, ulong rangeBytes) =>
            start >= rangeStart && start - rangeStart <= rangeBytes && bytes <= rangeBytes - (start - rangeStart);

        private static bool InFile(ulong offset, ulong bytes, ulong length) => offset <= length && bytes <= length - offset;

        private static ushort U16(byte* at, ulong offset) => *(ushort*)(at + offset);

        private static uint U32(byte* at, ulong offset) => *(uint*)(at + offset);

        private static ulong U64(byte* at, ulong offset) => *(ulong*)(at + offset);
    }
}
