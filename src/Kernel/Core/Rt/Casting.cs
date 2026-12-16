namespace DotKernel.Core.Rt
{
    internal enum CastResult
    {
        No,
        Yes,
        // The runtime would decide this through generic variance, which the kernel does not support
        // (plan §21, "Kernel language subset"): the caller panics instead of answering wrongly.
        NeedsVariance,
    }

    // Whether a value of one type may be used as another (dotnet/runtime v11.0.1, Runtime.Base/src/System/
    // Runtime/TypeCast.cs, AreTypesAssignableInternalUncached), without the cast cache and without generic
    // variance. Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class Casting
    {
        // Assignability of `source` to `target`. `boxedSource` is true when the source is an object on the
        // heap (a cast), so a boxed value type may become an interface or object. `sizeEquivalence` lets
        // primitive element types of the same size match, as array element types do (int[] and uint[]).
        public static CastResult AreAssignable(MethodTable* source, MethodTable* target, bool boxedSource, bool sizeEquivalence = false)
        {
            if (source == target)
                return CastResult.Yes;

            if (target->IsInterface)
            {
                if (!boxedSource && source->IsValueType)
                    return CastResult.No;
                if (ImplementsInterface(source, target))
                    return CastResult.Yes;
                return target->HasGenericVariance ? CastResult.NeedsVariance : CastResult.No;
            }

            if (source->IsInterface)
                return IsSystemObject(target) ? CastResult.Yes : CastResult.No;

            if (target->IsParameterized)
            {
                if (!source->IsParameterized || source->ParameterizedShape != target->ParameterizedShape)
                    return CastResult.No;
                var sourceElement = source->RelatedParameterType;
                var element = sourceElement->ElementType;
                if (element == ElementType.Pointer || element == ElementType.ByRef || element == ElementType.FunctionPointer)
                    return CastResult.No;
                return AreAssignable(sourceElement, target->RelatedParameterType, boxedSource: false, sizeEquivalence: true);
            }

            if (target->ElementType == ElementType.FunctionPointer)
                return CastResult.No;

            if (source->IsArray)
                return IsValidArrayBaseType(target) ? CastResult.Yes : CastResult.No;
            if (source->IsParameterized || source->ElementType == ElementType.FunctionPointer)
                return CastResult.No;

            if (source->IsValueType)
            {
                if (sizeEquivalence && target->IsPrimitive)
                    return NormalisedIntegral(source->ElementType) == NormalisedIntegral(target->ElementType) ? CastResult.Yes : CastResult.No;
                if (!boxedSource)
                    return CastResult.No;
            }

            if (IsDerived(source, target))
                return CastResult.Yes;
            return target->HasGenericVariance && source->HasGenericVariance ? CastResult.NeedsVariance : CastResult.No;
        }

        // Whether an unbox from a boxed `boxed` to `target` is allowed (RuntimeExports.UnboxAnyTypeCompare):
        // the same type, or an enum and its underlying integral type, which share an element type.
        public static bool CanUnbox(MethodTable* boxed, MethodTable* target)
        {
            if (boxed == target)
                return true;
            if (boxed->ElementType != target->ElementType)
                return false;
            var element = target->ElementType;
            return element >= ElementType.SByte && element <= ElementType.UIntPtr;
        }

        private static bool ImplementsInterface(MethodTable* type, MethodTable* itf)
        {
            var interfaces = MethodTable.InterfaceMap(type);
            for (var i = 0; i < type->NumInterfaces; i++)
            {
                if (interfaces[i] == itf)
                    return true;
            }

            return false;
        }

        private static bool IsDerived(MethodTable* type, MethodTable* ancestor)
        {
            for (var current = type->BaseType; current != null; current = current->BaseType)
            {
                if (current == ancestor)
                    return true;
            }

            return false;
        }

        // System.Object: a class with no base type (interfaces have none either).
        private static bool IsSystemObject(MethodTable* type)
            => !type->IsParameterized && !type->IsInterface && type->RelatedType == null && type->ElementType == ElementType.Class;

        private static bool IsValidArrayBaseType(MethodTable* type)
            => type->ElementType == ElementType.SystemArray || IsSystemObject(type);

        // TypeCast.GetNormalizedIntegralArrayElementType: each unsigned integral type maps to its signed
        // twin, so int[] and uint[] are interchangeable; bool and char stay distinct.
        private static ElementType NormalisedIntegral(ElementType element)
        {
            var shift = (0b0010_1010_1010_0000 >> (int)element) & 1;
            return (ElementType)((int)element - shift);
        }
    }
}
