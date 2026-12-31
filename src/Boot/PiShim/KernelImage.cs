using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// kernel.elf (ELF gABI; AArch64 psABI for the relocations), as build/lib/link.sh makes it: position independent, with
    /// relocations relative to where it lies and no others. Everything is checked against the file before it is used. Pure: compiled into tests/Host.
    /// </summary>
    internal unsafe struct KernelImage
    {
        public const int MaxSegments = 8;

        private const ulong PageBytes = 4096;
        private const ulong MaxSpanBytes = 64UL << 20;
        private const uint Magic = 0x464C_457F;
        private const ushort ClassAndData64Little = 0x0102;
        private const ushort TypeDynamic = 3;
        private const ushort MachineAArch64 = 183;
        private const ulong HeaderBytes = 64;
        private const ulong ProgramHeaderBytes = 56;
        private const uint PtLoad = 1;
        private const uint PtDynamic = 2;
        private const uint PfExecute = 1;
        private const uint PfWrite = 2;
        private const ulong DtRela = 7;
        private const ulong DtRelaSize = 8;
        private const ulong RelaBytes = 24;
        private const uint RelocationRelative = 1027;           // R_AARCH64_RELATIVE

        private byte* _file;
        private ulong _fileBytes;
        private ulong _headers;
        private int _headerCount;
        private ulong _entry;
        private ulong _dynamic;
        private ulong _dynamicBytes;

        /// <summary>The page that it starts on when it is not moved.</summary>
        public ulong First { get; private set; }

        public ulong SpanBytes { get; private set; }

        /// <summary>How far it is moved must be a multiple of this.</summary>
        public ulong Alignment { get; private set; }

        public static bool TryRead(byte* file, ulong bytes, out KernelImage image)
        {
            image = default;
            if (bytes < HeaderBytes || *(uint*)file != Magic || *(ushort*)(file + 4) != ClassAndData64Little
                || *(ushort*)(file + 16) != TypeDynamic || *(ushort*)(file + 18) != MachineAArch64 || *(ushort*)(file + 54) != ProgramHeaderBytes)
                return false;
            image._file = file;
            image._fileBytes = bytes;
            image._entry = *(ulong*)(file + 24);
            image._headers = *(ulong*)(file + 32);
            image._headerCount = *(ushort*)(file + 56);
            if (!Fits(image._headers, (ulong)image._headerCount * ProgramHeaderBytes, bytes))
                return false;

            ulong end = 0;
            var alignment = PageBytes;
            for (var i = 0; i < image._headerCount; i++)
            {
                var header = image.Header(i);
                if (header->Type == PtDynamic)
                {
                    image._dynamic = header->Address;
                    image._dynamicBytes = header->MemoryBytes;
                }

                if (header->Type != PtLoad)
                    continue;
                // In order, each on pages of its own, none that can be both written and run.
                if (header->FileBytes > header->MemoryBytes || !Fits(header->Offset, header->FileBytes, bytes)
                    || header->Address < end || header->MemoryBytes > ulong.MaxValue - PageBytes - header->Address
                    || (header->Flags & (PfExecute | PfWrite)) == (PfExecute | PfWrite)
                    || (header->Alignment & (header->Alignment - 1)) != 0)
                    return false;
                if (end == 0)
                    image.First = header->Address & ~(PageBytes - 1);
                end = (header->Address + header->MemoryBytes + PageBytes - 1) & ~(PageBytes - 1);
                if (header->Alignment > alignment)
                    alignment = header->Alignment;
            }

            image.Alignment = alignment;
            image.SpanBytes = end - image.First;
            return end != 0 && image.SpanBytes <= MaxSpanBytes && image._entry >= image.First && image._entry < end;
        }

        /// <summary>Where it starts, when it is moved by <paramref name="slide"/>.</summary>
        public readonly ulong EntryAt(ulong slide) => _entry + slide;

        /// <summary>Puts it at <paramref name="destination"/>, which holds <see cref="SpanBytes"/>, to run <paramref name="slide"/> above where it was linked.</summary>
        public readonly bool TryLoad(byte* destination, ulong slide)
        {
            Clear(destination, SpanBytes);
            for (var i = 0; i < _headerCount; i++)
            {
                var header = Header(i);
                if (header->Type != PtLoad)
                    continue;
                var to = destination + (header->Address - First);
                var from = _file + header->Offset;
                for (ulong b = 0; b < header->FileBytes; b++)
                    to[b] = from[b];
            }

            return TryRelocate(destination, slide);
        }

        /// <summary>The <paramref name="index"/>-th part of it that is mapped as a whole: pages from the start of the image, and what may be done with them.</summary>
        public readonly bool TryGetSegment(int index, out ulong offset, out ulong bytes, out PageFlags flags)
        {
            offset = bytes = 0;
            flags = PageFlags.None;
            for (var i = 0; i < _headerCount; i++)
            {
                var header = Header(i);
                if (header->Type != PtLoad || index-- != 0)
                    continue;
                offset = (header->Address & ~(PageBytes - 1)) - First;
                bytes = ((header->Address + header->MemoryBytes + PageBytes - 1) & ~(PageBytes - 1)) - First - offset;
                flags = PageFlags.Read | ((header->Flags & PfWrite) != 0 ? PageFlags.Write : 0) | ((header->Flags & PfExecute) != 0 ? PageFlags.Execute : 0);
                return true;
            }

            return false;
        }

        /// <summary>The kernel's requests in the loaded image (LimineRequests.S), found as Limine finds them: by the mark before them.</summary>
        public readonly bool TryFindRequests(byte* loaded, out Requests* requests)
        {
            requests = null;
            for (ulong at = 0; Fits(at, 32 + (ulong)sizeof(Requests), SpanBytes); at += 8)
            {
                var words = (ulong*)(loaded + at);
                if (words[0] != 0xF6B8_F4B3_9DE7_D1AE || words[1] != 0xFAB9_1A69_40FC_B9CF || words[2] != 0x785C_6ED0_15D3_E316
                    || words[3] != 0x181E_920A_7852_B9D9)
                    continue;
                requests = (Requests*)(words + 4);
                return requests->BaseRevision.Magic == 0xF956_2B2D_5C95_A6C8 && requests->BaseRevision.LoadedRevision == 0x6A7B_3849_4453_6BDC;
            }

            return false;
        }

        private readonly bool TryRelocate(byte* loaded, ulong slide)
        {
            ulong table = 0;
            ulong bytes = 0;
            if (!InImage(_dynamic, _dynamicBytes))
                return false;
            for (ulong at = 0; Fits(at, 16, _dynamicBytes); at += 16)
            {
                var entry = (ulong*)(loaded + (_dynamic - First) + at);
                if (entry[0] == 0)
                    break;
                if (entry[0] == DtRela)
                    table = entry[1];
                else if (entry[0] == DtRelaSize)
                    bytes = entry[1];
            }

            if (bytes == 0)
                return true;
            if (!InImage(table, bytes))
                return false;
            for (ulong at = 0; Fits(at, RelaBytes, bytes); at += RelaBytes)
            {
                var entry = (ulong*)(loaded + (table - First) + at);
                if ((uint)entry[1] != RelocationRelative || !InImage(entry[0], 8))
                    return false;
                *(ulong*)(loaded + (entry[0] - First)) = entry[2] + slide;
            }

            return true;
        }

        private readonly bool InImage(ulong address, ulong bytes) => address >= First && Fits(address - First, bytes, SpanBytes);

        private readonly ProgramHeader* Header(int index) => (ProgramHeader*)(_file + _headers + (ulong)index * ProgramHeaderBytes);

        private static void Clear(byte* start, ulong bytes)
        {
            for (ulong i = 0; i < bytes / 8; i++)
                ((ulong*)start)[i] = 0;
        }

        private static bool Fits(ulong offset, ulong length, ulong size) => offset <= size && length <= size - offset;

        // Read from the file, never written.
#pragma warning disable CS0649
        private struct ProgramHeader
        {
            public uint Type;
            public uint Flags;
            public ulong Offset;
            public ulong Address;
            public ulong PhysicalAddress;
            public ulong FileBytes;
            public ulong MemoryBytes;
            public ulong Alignment;
        }
#pragma warning restore CS0649
    }
}
