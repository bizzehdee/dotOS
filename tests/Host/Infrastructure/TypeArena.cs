using DotKernel.Core.Rt;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Lays out NativeAOT MethodTables in unmanaged memory as ILC does (dotnet/runtime v11.0.1,
/// MethodTable.cs): the 24-byte header, the vtable, the interface map, then the optional fields as
/// 32-bit relative pointers (type manager, writable data, dispatch map, sealed vtable, generic
/// definition and composition), with the dispatch map and sealed vtable placed after the type.
/// </summary>
public sealed unsafe class TypeArena : IDisposable
{
    private const uint ParameterizedKind = 0x0002_0000;
    private const uint HasDispatchMapFlag = 0x0004_0000;
    private const uint HasSealedVTableEntriesFlag = 0x0040_0000;
    private const uint GenericVarianceFlag = 0x0080_0000;
    private const uint IsGenericFlag = 0x0200_0000;

    private readonly NativeBuffer _buffer = new(1 << 20, 16);
    private int _used;

    /// <summary>A class or value type, optionally with interfaces, a dispatch map and sealed slots.</summary>
    internal MethodTable* Define(
        ElementType element,
        MethodTable* baseType = null,
        uint baseSize = 24,
        nint[]? vtable = null,
        MethodTable*[]? interfaces = null,
        DispatchMapEntry[]? standardEntries = null,
        DispatchMapEntry[]? defaultEntries = null,
        nint[]? sealedSlots = null,
        bool variance = false,
        MethodTable* genericArgument = null,
        uint flagsEx = 0)
    {
        vtable ??= [];
        interfaces ??= [];
        var hasMap = standardEntries != null || defaultEntries != null;
        var hasSealed = sealedSlots != null;
        var isGeneric = genericArgument != null;

        var flags = ((uint)element << 26) | flagsEx;
        if (hasMap)
            flags |= HasDispatchMapFlag;
        if (hasSealed)
            flags |= HasSealedVTableEntriesFlag;
        if (variance)
            flags |= GenericVarianceFlag;
        if (isGeneric)
            flags |= IsGenericFlag;

        var optionalCount = 2 + (hasMap ? 1 : 0) + (hasSealed ? 1 : 0) + (isGeneric ? 2 : 0);
        var size = MethodTable.HeaderSize + 8 * vtable.Length + 8 * interfaces.Length + 4 * optionalCount;
        var type = (MethodTable*)Take(size);
        type->Flags = flags;
        type->BaseSize = baseSize;
        type->RelatedType = baseType;
        type->NumVtableSlots = (ushort)vtable.Length;
        type->NumInterfaces = (ushort)interfaces.Length;

        for (var i = 0; i < vtable.Length; i++)
            MethodTable.VTable(type)[i] = vtable[i];
        for (var i = 0; i < interfaces.Length; i++)
            MethodTable.InterfaceMap(type)[i] = interfaces[i];

        var optional = (byte*)(MethodTable.InterfaceMap(type) + interfaces.Length);
        var field = optional + 8;   // past the type manager indirection and the writable data
        if (hasMap)
        {
            var standard = standardEntries ?? [];
            var defaults = defaultEntries ?? [];
            var map = (DispatchMap*)Take(8 + 6 * (standard.Length + defaults.Length));
            map->StandardEntryCount = (ushort)standard.Length;
            map->DefaultEntryCount = (ushort)defaults.Length;
            var entries = DispatchMap.Entries(map);
            for (var i = 0; i < standard.Length; i++)
                entries[i] = standard[i];
            for (var i = 0; i < defaults.Length; i++)
                entries[standard.Length + i] = defaults[i];
            WriteRelative(field, map);
            field += 4;
        }

        if (hasSealed)
        {
            var table = Take(4 * sealedSlots!.Length);
            for (var i = 0; i < sealedSlots.Length; i++)
                WriteRelative(table + 4 * i, (void*)sealedSlots[i]);
            WriteRelative(field, table);
            field += 4;
        }

        if (isGeneric)
        {
            field += 4;     // the generic definition, which the kernel does not read
            WriteRelative(field, genericArgument);
        }

        return type;
    }

    /// <summary>An array type: parameterized, with a component size and the element type as related type.</summary>
    internal MethodTable* Array(MethodTable* element, ushort componentSize = 8, uint baseSize = 24)
    {
        var type = (MethodTable*)Take(MethodTable.HeaderSize + 8);
        type->Flags = MethodTable.HasComponentSizeFlag | ((uint)ElementType.SzArray << 26) | ParameterizedKind | componentSize;
        type->BaseSize = baseSize;
        type->RelatedType = element;
        return type;
    }

    /// <summary>A distinct address in the arena standing in for a method's code, within a relative pointer's reach.</summary>
    internal nint Code() => (nint)Take(16);

    internal static DispatchMapEntry Entry(ushort interfaceIndex, ushort interfaceSlot, ushort implementationSlot)
        => new() { InterfaceIndex = interfaceIndex, InterfaceSlot = interfaceSlot, ImplementationSlot = implementationSlot };

    /// <summary>Zeroed memory from the arena, 16-byte aligned.</summary>
    internal byte* Take(int size)
    {
        var offset = (_used + 15) & ~15;
        if (offset + size > _buffer.Size)
            throw new InvalidOperationException("The type arena is full.");
        _used = offset + size;
        return _buffer.Pointer + offset;
    }

    internal static void WriteRelative(byte* location, void* target) => *(int*)location = checked((int)((byte*)target - location));

    public void Dispose() => _buffer.Dispose();
}
