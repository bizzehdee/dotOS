using System.Runtime.InteropServices;

namespace DotKernel.Core.Rt
{
    // A NativeAOT MethodTable as ILC lays it out (dotnet/runtime v11.0.1: nativeaot/Runtime/inc/MethodTable.h,
    // Common/Internal/Runtime/MethodTable.cs and MethodTable.Constants.cs). A 24-byte header (flags, base
    // size, related type, vtable slot count, interface count, hash code), then the vtable, then the
    // interface map (absolute pointers), then optional fields reached through 32-bit relative pointers.
    //
    // Base size counts the 8-byte object header that sits before the object, so a block of BaseSize bytes
    // holds the object at block + 8. ILC emits no dynamic types for the kernel, so the dynamic-type layout
    // is not read. Pure: compiled into the kernel and into tests/Host.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MethodTable
    {
        public const uint HasComponentSizeFlag = 0x8000_0000;
        public const ulong ObjectHeaderSize = 8;
        public const int HeaderSize = 24;

        private const uint KindMask = 0x0003_0000;
        private const uint ParameterizedKind = 0x0002_0000;
        private const uint HasDispatchMapFlag = 0x0004_0000;
        private const uint IsDynamicTypeFlag = 0x0008_0000;
        private const uint HasFinalizerFlag = 0x0010_0000;
        private const uint HasSealedVTableEntriesFlag = 0x0040_0000;
        private const uint GenericVarianceFlag = 0x0080_0000;
        private const uint HasPointersFlag = 0x0100_0000;
        private const uint IsGenericFlag = 0x0200_0000;
        private const uint ElementTypeMask = 0x7C00_0000;
        private const int ElementTypeShift = 26;

        private const uint ValueTypeFieldPaddingMask = 0x00E0;
        private const int ValueTypeFieldPaddingShift = 5;
        private const uint NullableValueOffsetMask = 0x0700;
        private const int NullableValueOffsetShift = 8;

        // A relative pointer is a 32-bit offset from its own address (MethodTable.SupportsRelativePointers
        // is true for ILC's x64, arm64 and riscv64 targets: the references are R_*_PC32 / PREL32).
        private const uint RelativePointerSize = 4;

        // The largest array length .NET allows (int.MaxValue, spelled out for the kernel's corlib).
        private const long MaxLength = 0x7FFF_FFFF;

        public uint Flags;
        public uint BaseSize;
        public MethodTable* RelatedType;
        public ushort NumVtableSlots;
        public ushort NumInterfaces;
        public uint HashCode;

        public readonly bool HasComponentSize => (Flags & HasComponentSizeFlag) != 0;

        public readonly ushort ComponentSize => HasComponentSize ? (ushort)Flags : (ushort)0;

        // The extra flags share the low 16 bits with the component size, so arrays and strings have none.
        private readonly uint FlagsEx => HasComponentSize ? 0 : Flags & 0xFFFF;

        public readonly ElementType ElementType => (ElementType)((Flags & ElementTypeMask) >> ElementTypeShift);

        public readonly bool IsInterface => ElementType == ElementType.Interface;

        public readonly bool IsArray => ElementType == ElementType.Array || ElementType == ElementType.SzArray;

        public readonly bool IsParameterized => (Flags & KindMask) == ParameterizedKind;

        public readonly bool IsValueType => ElementType < ElementType.Class;

        public readonly bool IsPrimitive => ElementType < ElementType.ValueType;

        public readonly bool IsNullable => ElementType == ElementType.Nullable;

        public readonly bool IsDynamic => (Flags & IsDynamicTypeFlag) != 0;

        public readonly bool IsGeneric => (Flags & IsGenericFlag) != 0;

        public readonly bool HasGenericVariance => (Flags & GenericVarianceFlag) != 0;

        public readonly bool HasDispatchMap => (Flags & HasDispatchMapFlag) != 0;

        public readonly bool HasFinalizer => (Flags & HasFinalizerFlag) != 0;

        public readonly bool HasSealedVTableEntries => (Flags & HasSealedVTableEntriesFlag) != 0;

        public readonly bool ContainsReferences => (Flags & HasPointersFlag) != 0;

        // A class's base type, or null for System.Object and interfaces. For an array, pointer or byref
        // the related type is the element type instead (RelatedParameterType).
        public readonly MethodTable* BaseType => IsParameterized ? null : RelatedType;

        public readonly MethodTable* RelatedParameterType => IsParameterized ? RelatedType : null;

        // For arrays the base size is the shape: single-dimensional and each rank of multi-dimensional
        // array differ, so two arrays are only compatible when it is equal.
        public readonly uint ParameterizedShape => BaseSize;

        // The bytes of a value type's fields, as a local or a boxed payload holds them.
        public readonly uint ValueTypeSize
            => BaseSize - (uint)(ObjectHeaderSize + (ulong)sizeof(void*)) - ((FlagsEx & ValueTypeFieldPaddingMask) >> ValueTypeFieldPaddingShift);

        public readonly uint NullableValueOffset => 1u << (int)((FlagsEx & NullableValueOffsetMask) >> NullableValueOffsetShift);

        public static nint* VTable(MethodTable* type) => (nint*)((byte*)type + HeaderSize);

        public static MethodTable** InterfaceMap(MethodTable* type) => (MethodTable**)(VTable(type) + type->NumVtableSlots);

        // The optional fields, in the order GetFieldOffset gives them: type manager indirection, writable
        // data, dispatch map (if any), finalizer (if any), sealed vtable (if any), generic definition and
        // generic composition (if generic).
        private static byte* OptionalFields(MethodTable* type) => (byte*)(InterfaceMap(type) + type->NumInterfaces);

        public static DispatchMap* DispatchMap(MethodTable* type)
        {
            if (!type->HasDispatchMap)
                return null;
            return (DispatchMap*)FollowRelative(OptionalFields(type) + 2 * RelativePointerSize);
        }

        private static byte* SealedVTable(MethodTable* type)
        {
            if (!type->HasSealedVTableEntries)
                return null;
            var offset = 2 * RelativePointerSize;
            if (type->HasDispatchMap)
                offset += RelativePointerSize;
            if (type->HasFinalizer)
                offset += RelativePointerSize;
            return FollowRelative(OptionalFields(type) + offset);
        }

        // The code address of sealed slot `slot`, or 0 when the type has no sealed vtable.
        public static nint SealedVirtualSlot(MethodTable* type, uint slot)
        {
            var table = SealedVTable(type);
            if (table == null)
                return 0;
            return (nint)FollowRelative(table + slot * RelativePointerSize);
        }

        private static byte* GenericFields(MethodTable* type)
        {
            var offset = 2 * RelativePointerSize;
            if (type->HasDispatchMap)
                offset += RelativePointerSize;
            if (type->HasFinalizer)
                offset += RelativePointerSize;
            if (type->HasSealedVTableEntries)
                offset += RelativePointerSize;
            return OptionalFields(type) + offset;
        }

        // The T of a Nullable<T>: its single generic argument, stored in place in the composition field.
        public static MethodTable* NullableType(MethodTable* type)
        {
            if (!type->IsNullable || !type->IsGeneric)
                return null;
            return (MethodTable*)FollowRelative(GenericFields(type) + RelativePointerSize);
        }

        private static byte* FollowRelative(byte* location) => location + *(int*)location;

        // The bytes an instance needs, header included, rounded up to 8: BaseSize for an object,
        // BaseSize + length x ComponentSize for an array. False for a negative or oversized length.
        public static bool TryGetAllocationSize(MethodTable* type, long length, out ulong bytes)
        {
            bytes = 0;
            if (length < 0 || length > MaxLength)
                return false;
            var size = (ulong)type->BaseSize + (ulong)length * type->ComponentSize;
            bytes = (size + 7) & ~7UL;
            return true;
        }
    }

    // The runtime's EETypeElementType (MethodTable.Constants.cs). Enums are stored as their underlying type.
    internal enum ElementType : byte
    {
        Unknown = 0x00,
        Void = 0x01,
        Boolean = 0x02,
        Char = 0x03,
        SByte = 0x04,
        Byte = 0x05,
        Int16 = 0x06,
        UInt16 = 0x07,
        Int32 = 0x08,
        UInt32 = 0x09,
        Int64 = 0x0A,
        UInt64 = 0x0B,
        IntPtr = 0x0C,
        UIntPtr = 0x0D,
        Single = 0x0E,
        Double = 0x0F,
        ValueType = 0x10,
        Nullable = 0x12,
        Class = 0x14,
        Interface = 0x15,
        SystemArray = 0x16,
        Array = 0x17,
        SzArray = 0x18,
        ByRef = 0x19,
        Pointer = 0x1A,
        FunctionPointer = 0x1B,
    }

    // A type's interface implementations (MethodTable.cs, DispatchMap): four counts, then 6-byte entries
    // (interface index, interface slot, implementation slot), standard entries before default ones.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DispatchMap
    {
        public ushort StandardEntryCount;
        public ushort DefaultEntryCount;
        public ushort StandardStaticEntryCount;
        public ushort DefaultStaticEntryCount;

        public static DispatchMapEntry* Entries(DispatchMap* map) => (DispatchMapEntry*)((byte*)map + 8);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DispatchMapEntry
    {
        public ushort InterfaceIndex;
        public ushort InterfaceSlot;
        public ushort ImplementationSlot;
    }
}
