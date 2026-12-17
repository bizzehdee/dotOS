
namespace DotKernel.Core.Rt
{
    // The start-up work NativeAOT's runtime does for a module before managed code runs, as far as the kernel
    // needs it (StartupCodeHelpers.InitializeModules in dotnet/runtime v11.0.1): GC static bases, and the
    // interface dispatch tables. It runs first thing in boot, so no kernel code ever sees a GC static base
    // that is still an unprocessed cell. The bases come from a fixed arena in the image rather than the
    // heap, which does not exist yet; they are never freed. The user runtime (#30) runs the same code first
    // thing in a user image.
    internal static unsafe class RuntimeStartup
    {
        // ReadyToRunSectionType values for start-up work the kernel does not do (ModuleHeaders.cs).
        private const int GcStaticRegionSection = 201;
        private const int EagerClassConstructors = 205;
        private const int DehydratedData = 207;
        private const int ModuleInitializerList = 213;

        private const uint ArenaSize = 16 * 1024;

        private static Arena s_arena;
        private static uint s_arenaUsed;
        private static int s_bases;

        /// <summary>Prepares the module whose ILC header (<c>__ReadyToRunHeader</c>) is at <paramref name="header"/>.</summary>
        public static void Initialise(byte* header)
        {
            if (!ReadyToRunHeader.IsSupported(header))
                RuntimeFailure.Now("ILC's module header is not a version this runtime reads");

            // ILC emits none of these for the kernel today; if a later version does, the image needs work at
            // start-up that the kernel would silently skip.
            if (HasSection(header, EagerClassConstructors) || HasSection(header, DehydratedData) || HasSection(header, ModuleInitializerList))
                RuntimeFailure.Now("the image needs start-up work the runtime does not do");

            if (ReadyToRunHeader.TryFindSection(header, GcStaticRegionSection, out var region, out var length))
            {
                s_bases = GcStaticRegion.Initialise(region, length, &AllocateFromArena);
                if (s_bases < 0)
                    RuntimeFailure.Now("GC static bases do not fit in their arena");
            }

            InterfaceDispatch.Initialise(header);
        }

        private static bool HasSection(byte* header, int section)
            => ReadyToRunHeader.TryFindSection(header, section, out _, out var length) && length != 0;

        // A zeroed object of `type`: its block (header included) from the arena, 8-byte aligned, with the
        // MethodTable set. Null when the arena is full.
        private static byte* AllocateFromArena(MethodTable* type)
        {
            var size = ((ulong)type->BaseSize + 7) & ~7UL;
            if (size > ArenaSize - s_arenaUsed)
                return null;

            fixed (Arena* arenaBlock = &s_arena)
            {
                var arena = arenaBlock->Bytes;
                var block = (byte*)(((ulong)arena + 7) & ~7UL) + s_arenaUsed;
                if ((ulong)(block - arena) + size > ArenaSize)
                    return null;
                s_arenaUsed += (uint)size;
                var instance = block + MethodTable.ObjectHeaderSize;
                *(MethodTable**)instance = type;
                return instance;
            }
        }

        private struct Arena
        {
            public fixed byte Bytes[(int)ArenaSize];
        }
    }
}
