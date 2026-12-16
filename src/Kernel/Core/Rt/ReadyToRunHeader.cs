namespace DotKernel.Core.Rt
{
    // The module header ILC emits as __ReadyToRunHeader (dotnet/runtime v11.0.1, Common/Internal/Runtime/
    // ModuleHeaders.cs; nativeaot/Runtime/TypeManager.cpp): signature 'RTR', major and minor version,
    // flags, then a count of 16-byte rows { int32 section id, int32 length, pointer start }. The kernel
    // reads the interface dispatch sections from it. Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class ReadyToRunHeader
    {
        public const uint Signature = 0x0052_5452;
        public const ushort MajorVersion = 26;
        public const int RowSize = 16;
        public const int Size = 16;

        // ReadyToRunSectionType values (ModuleHeaders.cs), and ReadonlyBlobRegionStart (300) plus the
        // NativeReferences blob id (31, MetadataBlob.cs).
        public const int InterfaceDispatchCellInfoRegion = 209;
        public const int InterfaceDispatchCellRegion = 210;
        public const int GvmDispatchCellRegion = 215;
        public const int NativeReferences = 300 + 31;

        // Whether the header is one this reader understands. Another major version may lay the rows out
        // differently, so it is refused rather than guessed at.
        public static bool IsSupported(byte* header)
            => header != null
                && *(uint*)header == Signature
                && *(ushort*)(header + 4) == MajorVersion
                && header[14] == RowSize;

        public static bool TryFindSection(byte* header, int sectionId, out byte* start, out uint length)
        {
            start = null;
            length = 0;
            if (!IsSupported(header))
                return false;

            var count = *(ushort*)(header + 12);
            var rows = header + Size;
            for (var i = 0; i < count; i++)
            {
                var row = rows + i * RowSize;
                if (*(int*)row != sectionId)
                    continue;
                var rowLength = *(int*)(row + 4);
                if (rowLength < 0)
                    return false;
                start = *(byte**)(row + 8);
                length = (uint)rowLength;
                return start != null;
            }

            return false;
        }

        // An entry of the native references table: a 32-bit offset from the entry itself
        // (ExternalReferencesTable.GetAddressFromIndex, relative pointers). Null when out of range.
        public static void* NativeReference(byte* table, uint length, uint index)
        {
            if (index >= length / 4)
                return null;
            var entry = table + index * 4;
            return entry + *(int*)entry;
        }
    }
}
