using DotKernel.Core.Elf;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// This program's own TLS template and the architecture's TLS variant (#42), read once from the ELF headers the kernel
    /// mapped at <c>StartInfo.ImageBase</c>, so a new thread's block can be laid out (<see cref="TlsLayout"/>) and filled
    /// as the kernel lays out the main thread's. A static PIE from <c>build/lib/link.sh</c> maps its first segment from
    /// file offset 0, headers included.
    /// </summary>
    internal static unsafe class ImageTls
    {
        public const ushort MachineX64 = 62;
        public const ushort MachineArm64 = 183;
        public const ushort MachineRiscV = 243;

        private const uint ProgramLoad = 1;
        private const uint ProgramTls = 7;

        private static ulong s_loadBase;
        private static ulong s_templateAddress;
        private static ulong s_fileBytes;
        private static ulong s_memoryBytes;
        private static ulong s_align;

        /// <summary>The ELF e_machine of this program.</summary>
        public static ushort Machine { get; private set; }

        /// <summary>The layout of one thread's block: data, thread pointer and control block.</summary>
        public static TlsLayout Layout { get; private set; }

        /// <summary>Reads the headers at <paramref name="imageBase"/>; false when they are not what the link produces.</summary>
        public static bool Initialise(ulong imageBase)
        {
            var header = (byte*)imageBase;
            if (*(uint*)header != 0x464C_457F)
                return false;
            Machine = *(ushort*)(header + 18);
            var programHeaders = header + *(ulong*)(header + 32);
            var entrySize = *(ushort*)(header + 54);
            var count = *(ushort*)(header + 56);

            ulong loadBase = 0;
            var sawLoad = false;
            for (var i = 0; i < count; i++)
            {
                var entry = programHeaders + i * entrySize;
                var type = *(uint*)entry;
                var virtualAddress = *(ulong*)(entry + 16);
                if (type == ProgramLoad && !sawLoad)
                {
                    if (*(ulong*)(entry + 8) != 0)
                        return false;
                    loadBase = imageBase - (virtualAddress & ~(AddressRanges.PageBytes - 1));
                    sawLoad = true;
                }
                else if (type == ProgramTls)
                {
                    s_templateAddress = virtualAddress;
                    s_fileBytes = *(ulong*)(entry + 32);
                    s_memoryBytes = *(ulong*)(entry + 40);
                    s_align = *(ulong*)(entry + 48);
                }
            }

            if (!sawLoad)
                return false;
            s_loadBase = loadBase;
            s_templateAddress += loadBase;
            var above = Machine != MachineX64;
            var controlBlock = Machine == MachineRiscV ? 0UL : 16UL;
            Layout = TlsLayout.Compute(above, controlBlock, s_memoryBytes, s_align);
            return true;
        }

        /// <summary>Where this program has the part that its first program header of <paramref name="type"/> describes.</summary>
        public static bool TryFindProgram(ulong imageBase, uint type, out ulong address, out ulong bytes)
        {
            var header = (byte*)imageBase;
            var entry = header + *(ulong*)(header + 32);
            for (int i = *(ushort*)(header + 56); i != 0; i--)
            {
                if (*(uint*)entry == type)
                {
                    address = s_loadBase + *(ulong*)(entry + 16);
                    bytes = *(ulong*)(entry + 40);
                    return true;
                }

                entry += *(ushort*)(header + 54);
            }

            address = bytes = 0;
            return false;
        }

        /// <summary>Fills a zeroed block at <paramref name="block"/> (aligned to the layout's alignment) and returns its thread pointer.</summary>
        public static ulong Fill(ulong block)
        {
            var layout = Layout;
            var data = (byte*)(block + layout.DataOffset);
            var template = (byte*)s_templateAddress;
            for (ulong i = 0; i < s_fileBytes; i++)
                data[i] = template[i];
            var threadPointer = block + layout.ThreadPointerOffset;
            if (Machine == MachineX64)
                *(ulong*)threadPointer = threadPointer;
            return threadPointer;
        }
    }
}
