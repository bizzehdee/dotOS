using Internal.Runtime.CompilerHelpers;
using System.Runtime;
using System.Runtime.CompilerServices;

namespace DotKernel.Core.Rt
{
    // Casts, covariant array stores, boxing and unboxing (dotnet/runtime v11.0.1, Runtime.Base/src/System/
    // Runtime/TypeCast.cs and RuntimeExports.cs). ILC calls DotOS.Corlib's System.Runtime.TypeCast and
    // RuntimeExports by name; those forward here through [RuntimeImport]. Where the runtime would throw,
    // the kernel panics, because `throw` is a panic in the kernel (plan §20).
    internal static unsafe class CastHelpers
    {
        // An object reference points at its MethodTable pointer; array elements start after the 32-bit
        // length and its padding, and a boxed value after the MethodTable pointer.
        private const ulong ArrayLengthOffset = 8;
        private const ulong ArrayDataOffset = 16;
        private const ulong BoxedDataOffset = 8;

        [RuntimeExport("DkIsInstanceOf")]
        private static object IsInstanceOf(MethodTable* target, object obj)
        {
            if (obj == null)
                return null;
            return IsAssignable(TypeOf(obj), target) ? obj : null;
        }

        [RuntimeExport("DkCheckCast")]
        private static object CheckCast(MethodTable* target, object obj)
        {
            if (obj != null && !IsAssignable(TypeOf(obj), target))
                RuntimeFailure.Throw(ExceptionKind.InvalidCast, "invalid cast", "from", (ulong)TypeOf(obj), "to", (ulong)target);
            return obj;
        }

        // Stores `obj` into a reference-type array whose element type may be a base type of obj's type.
        [RuntimeExport("DkStelemRef")]
        private static void StoreElement(object array, nint index, object obj)
        {
            var slot = Element(array, index);
            if (obj != null)
            {
                var element = TypeOf(array)->RelatedParameterType;
                var type = TypeOf(obj);
                if (type != element && !IsAssignable(type, element))
                    RuntimeFailure.Throw(ExceptionKind.ArrayTypeMismatch, "array element type mismatch", "array of", (ulong)element, "value", (ulong)type);
            }

            // A reference stored through a ref: ILC routes it through the checked write barrier.
            Unsafe.AsRef<object>(slot) = obj;
        }

        // The address of an element, for a `ref` to it: only when the array's element type is exactly the
        // static type, or a write through the ref could break the array's covariance.
        [RuntimeExport("DkLdelemaRef")]
        private static byte* ElementAddress(object array, nint index, MethodTable* elementType)
        {
            var slot = Element(array, index);
            var element = TypeOf(array)->RelatedParameterType;
            if (element != elementType)
                RuntimeFailure.Throw(ExceptionKind.ArrayTypeMismatch, "array element type mismatch", "array of", (ulong)element, "reference to", (ulong)elementType);
            return slot;
        }

        [RuntimeExport("DkBox")]
        private static object Box(MethodTable* type, byte* data)
        {
            if (type->IsNullable)
            {
                if (data[0] == 0)
                    return null;
                data += type->NullableValueOffset;
                type = MethodTable.NullableType(type);
                if (type == null)
                    RuntimeFailure.Now("Nullable without a value type");
            }

            var box = Allocation.NewObject(type);
            Copy(AddressOf(box) + BoxedDataOffset, data, type->ValueTypeSize);
            return box;
        }

        [RuntimeExport("DkUnbox")]
        private static byte* Unbox(MethodTable* target, object obj)
        {
            if (obj == null)
                RuntimeFailure.Throw(ExceptionKind.NullReference, "unbox of null", "to", (ulong)target);
            if (!Casting.CanUnbox(TypeOf(obj), target))
                RuntimeFailure.Throw(ExceptionKind.InvalidCast, "invalid cast", "from", (ulong)TypeOf(obj), "to", (ulong)target);
            return AddressOf(obj) + BoxedDataOffset;
        }

        // Unboxes into a Nullable<T> at `data`: null gives an empty Nullable, a boxed T one holding it.
        [RuntimeExport("DkUnboxNullable")]
        private static void UnboxNullable(byte* data, MethodTable* nullable, object obj)
        {
            if (obj == null)
            {
                Zero(data, nullable->ValueTypeSize);
                return;
            }

            var type = TypeOf(obj);
            if (type != MethodTable.NullableType(nullable))
                RuntimeFailure.Throw(ExceptionKind.InvalidCast, "invalid cast", "from", (ulong)type, "to", (ulong)nullable);
            data[0] = 1;
            Copy(data + nullable->NullableValueOffset, AddressOf(obj) + BoxedDataOffset, type->ValueTypeSize);
        }

        [RuntimeExport("DkUnboxTypeTest")]
        private static void UnboxTypeTest(MethodTable* type, MethodTable* boxType)
        {
            if (!Casting.CanUnbox(type, boxType))
                RuntimeFailure.Throw(ExceptionKind.InvalidCast, "invalid cast", "from", (ulong)boxType, "to", (ulong)type);
        }

        public static MethodTable* TypeOf(object obj) => *(MethodTable**)AddressOf(obj);

        public static byte* AddressOf(object obj) => (byte*)Unsafe.As<object, nint>(ref obj);

        private static bool IsAssignable(MethodTable* source, MethodTable* target)
        {
            var result = Casting.AreAssignable(source, target, boxedSource: true);
            if (result == CastResult.NeedsVariance)
                RuntimeFailure.WithTypes("cast needs generic variance", "from", (ulong)source, "to", (ulong)target);
            return result == CastResult.Yes;
        }

        private static byte* Element(object array, nint index)
        {
            var address = AddressOf(array);
            var length = *(uint*)(address + ArrayLengthOffset);
            if ((nuint)index >= length)
                RuntimeFailure.Throw(ExceptionKind.IndexOutOfRange, "array index out of range");
            return address + ArrayDataOffset + (ulong)index * (ulong)sizeof(void*);
        }

        private static void Copy(byte* destination, byte* source, uint length)
        {
            for (uint i = 0; i < length; i++)
                destination[i] = source[i];
        }

        private static void Zero(byte* destination, uint length)
        {
            for (uint i = 0; i < length; i++)
                destination[i] = 0;
        }
    }
}
