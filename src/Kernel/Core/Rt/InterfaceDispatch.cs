using System.Runtime;
using System.Runtime.CompilerServices;

namespace DotKernel.Core.Rt
{
    // Interface calls ILC could not devirtualise (docs/toolchain.md, "Interface dispatch"). Each call site
    // has a 16-byte cell in ReadyToRun section 210; RhpInterfaceDispatch (Hal/<Arch>/RuntimeStubs.S) jumps
    // to the cell's cached target when the object's type matches, and calls ResolveAndCache otherwise.
    // The cell's index finds its interface and slot in section 209, and the object's dispatch map the code
    // (Dispatch.cs, CachedInterfaceDispatch.cs and DispatchResolve.cs in dotnet/runtime v11.0.1).
    internal static unsafe class InterfaceDispatch
    {
        private const ulong CellSize = 16;

        private static bool s_ready;
        private static byte* s_cells;
        private static uint s_cellsLength;
        private static NativeFormat s_cellInfo;
        private static byte* s_references;
        private static uint s_referencesLength;
        private static byte* s_gvmCells;
        private static uint s_gvmCellsLength;

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_dispatch_cell_publish")]
        private static extern void PublishCell(nint cell, nint type, nint target);

        // Finds the sections once, early in boot (RuntimeStartup). A kernel with no interface call has no
        // cell sections.
        public static void Initialise(byte* header)
        {
            ReadyToRunHeader.TryFindSection(header, ReadyToRunHeader.InterfaceDispatchCellRegion, out s_cells, out s_cellsLength);
            ReadyToRunHeader.TryFindSection(header, ReadyToRunHeader.GvmDispatchCellRegion, out s_gvmCells, out s_gvmCellsLength);
            if (ReadyToRunHeader.TryFindSection(header, ReadyToRunHeader.InterfaceDispatchCellInfoRegion, out var info, out var infoLength))
                s_cellInfo = new NativeFormat(info, infoLength);
            ReadyToRunHeader.TryFindSection(header, ReadyToRunHeader.NativeReferences, out s_references, out s_referencesLength);
            s_ready = true;
        }

        [RuntimeExport("DkResolveInterfaceDispatch")]
        private static nint ResolveAndCache(object obj, nint cell)
        {
            var target = Resolve(obj, cell);
            PublishCell(cell, (nint)CastHelpers.TypeOf(obj), target);
            return target;
        }

        // The resolve-only form ILC uses where it needs the target as a value (generic virtual method cells).
        [RuntimeExport("RhpDispatchResolve")]
        private static nint ResolveOnly(object obj, nint cell)
        {
            if (obj == null)
                return 0;
            return ResolveAndCache(obj, cell);
        }

        private static nint Resolve(object obj, nint cell)
        {
            if (!s_ready)
                RuntimeFailure.Now("interface call before the runtime helpers are initialised");

            var address = (byte*)cell;
            var type = CastHelpers.TypeOf(obj);
            if (Contains(s_gvmCells, s_gvmCellsLength, address))
                RuntimeFailure.WithTypes("generic virtual methods are not supported in the kernel", "type", (ulong)type);
            if (!Contains(s_cells, s_cellsLength, address))
                RuntimeFailure.Now("interface call through an unknown dispatch cell");

            var index = (ulong)(address - s_cells) / CellSize;
            if (!s_cellInfo.TryGetInterfaceCellInfo((uint)index, out var interfaceIndex, out var slot) || slot > 0xFFFF)
                RuntimeFailure.Now("no dispatch information for an interface call");
            var itf = (MethodTable*)ReadyToRunHeader.NativeReference(s_references, s_referencesLength, interfaceIndex);
            if (itf == null)
                RuntimeFailure.Now("no dispatch information for an interface call");

            var result = InterfaceResolution.Resolve(type, itf, (ushort)slot, out var target);
            switch (result)
            {
                case InterfaceResolutionResult.Found:
                    return target;
                case InterfaceResolutionResult.NeedsVariance:
                    RuntimeFailure.WithTypes("interface call needs generic variance", "type", (ulong)type, "interface", (ulong)itf);
                    break;
                case InterfaceResolutionResult.NoSingleImplementation:
                    RuntimeFailure.WithTypes("interface method has no single implementation", "type", (ulong)type, "interface", (ulong)itf);
                    break;
                default:
                    RuntimeFailure.WithTypes("no implementation for interface method", "type", (ulong)type, "interface", (ulong)itf);
                    break;
            }

            return 0;
        }

        private static bool Contains(byte* start, uint length, byte* address)
            => start != null && address >= start && (ulong)(address - start) < length && (ulong)(address - start) % CellSize == 0;
    }
}
