namespace DotKernel.Core.Rt
{
    internal enum InterfaceResolutionResult
    {
        Found,
        NotImplemented,
        // The interface method is reabstracted, or two default implementations conflict (a diamond).
        NoSingleImplementation,
        // Only generic variance could find an implementation; the kernel does not support it (plan §21).
        NeedsVariance,
    }

    // Finds the code that implements interface method `slot` of `itf` for an object of `type`
    // (dotnet/runtime v11.0.1, Runtime.Base/src/System/Runtime/DispatchResolve.cs,
    // FindInterfaceMethodImplementationTarget): the type's dispatch map and then each base type's, first
    // their standard entries and then their default-interface entries. A slot below the type's vtable
    // size is read from the object's own vtable (an override in a subclass wins); a higher one from the
    // sealed vtable of the type whose map matched. Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class InterfaceResolution
    {
        private const ushort DiamondSlot = 0xFFFE;
        private const ushort ReabstractionSlot = 0xFFFF;

        public static InterfaceResolutionResult Resolve(MethodTable* type, MethodTable* itf, ushort slot, out nint target)
        {
            target = 0;
            if (type == null || itf == null || !itf->IsInterface)
                return InterfaceResolutionResult.NotImplemented;

            for (var pass = 0; pass < 2; pass++)
            {
                var defaults = pass == 1;
                // An array's own dispatch map holds the interfaces it takes from the corlib's Array<T> (#47); its base,
                // System.Array, implements none, so the walk stops there (DispatchResolve.cs goes on to it).
                for (var current = type; current != null; current = current->IsArray ? null : current->BaseType)
                {
                    if (!TryFindImplementationSlot(current, itf, slot, defaults, out var implementation))
                        continue;

                    if (implementation == DiamondSlot || implementation == ReabstractionSlot)
                        return InterfaceResolutionResult.NoSingleImplementation;

                    target = implementation < current->NumVtableSlots
                        ? MethodTable.VTable(type)[implementation]
                        : MethodTable.SealedVirtualSlot(current, (uint)(implementation - current->NumVtableSlots));
                    return target != 0 ? InterfaceResolutionResult.Found : InterfaceResolutionResult.NotImplemented;
                }
            }

            return itf->HasGenericVariance || type->IsArray
                ? InterfaceResolutionResult.NeedsVariance
                : InterfaceResolutionResult.NotImplemented;
        }

        private static bool TryFindImplementationSlot(MethodTable* type, MethodTable* itf, ushort slot, bool defaults, out ushort implementation)
        {
            implementation = 0;
            var map = MethodTable.DispatchMap(type);
            if (map == null)
                return false;

            var first = defaults ? map->StandardEntryCount : 0;
            var end = defaults ? map->StandardEntryCount + map->DefaultEntryCount : map->StandardEntryCount;
            var entries = DispatchMap.Entries(map);
            var interfaces = MethodTable.InterfaceMap(type);
            for (var i = first; i < end; i++)
            {
                var entry = entries + i;
                if (entry->InterfaceSlot != slot || entry->InterfaceIndex >= type->NumInterfaces)
                    continue;
                if (interfaces[entry->InterfaceIndex] != itf)
                    continue;

                implementation = entry->ImplementationSlot;
                return true;
            }

            return false;
        }
    }
}
