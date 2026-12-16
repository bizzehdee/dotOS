namespace DotKernel.Core.Rt
{
    // The GC statics of types ILC could not preinitialise (dotnet/runtime v11.0.1, Common/src/Internal/
    // Runtime/CompilerHelpers/StartupCodeHelpers.cs, InitializeStatics). ReadyToRun section 201 is an
    // array of 32-bit relative pointers, each to an 8-byte cell. A cell whose relative pointer has bit 0
    // (Uninitialized) set holds the MethodTable of the type's statics object, and with bit 1
    // (HasPreInitializedData) also a relative pointer to its initial contents in the next 4 bytes. The
    // runtime allocates the object, copies those contents in, and stores the object's address over the
    // cell, which code then reads as the type's GC static base. Pure: compiled into the kernel and into
    // tests/Host.
    internal static unsafe class GcStaticRegion
    {
        private const nint Uninitialized = 0x1;
        private const nint HasPreInitializedData = 0x2;
        private const nint FlagMask = 0x3;

        // Allocates and fills each uninitialised block with `allocate` (a zeroed object of the MethodTable,
        // or null when out of memory). Returns the number of blocks initialised, or -1 when allocation
        // failed.
        public static int Initialise(byte* region, uint length, delegate*<MethodTable*, byte*> allocate)
        {
            var count = 0;
            for (uint offset = 0; offset + 4 <= length; offset += 4)
            {
                var cell = FollowRelative(region + offset);
                var value = (nint)FollowRelative(cell);
                if ((value & Uninitialized) == 0)
                    continue;

                var type = (MethodTable*)(value & ~FlagMask);
                var instance = allocate(type);
                if (instance == null)
                    return -1;

                if ((value & HasPreInitializedData) != 0)
                {
                    var data = FollowRelative(cell + 4);
                    var size = type->BaseSize - MethodTable.ObjectHeaderSize - (ulong)sizeof(void*);
                    var fields = instance + sizeof(void*);
                    for (ulong i = 0; i < size; i++)
                        fields[i] = data[i];
                }

                *(byte**)cell = instance;
                count++;
            }

            return count;
        }

        private static byte* FollowRelative(byte* location) => location + *(int*)location;
    }
}
