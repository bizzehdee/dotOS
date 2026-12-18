using System.Runtime;
using System.Runtime.CompilerServices;
using Internal.Runtime;

namespace System
{
    /// <summary>
    /// The base of structs (#44). Equality and hashing follow NativeAOT's: a struct of plain numbers compares its bytes;
    /// one with references or padding gets a <see cref="__GetFieldHelper"/> override from ILC, and compares field by field
    /// through each field's own <c>Equals</c>.
    /// </summary>
    public abstract class ValueType
    {
        internal const int UseFastHelper = -1;
        internal const int GetNumFields = -1;

        // ILC injects an override into every struct whose bytes cannot be compared: for GetNumFields it returns the field
        // count (or minus the end of the last field, when the bytes up to there can be compared), and for a field index the
        // field's offset in the value and its type's MethodTable. A struct without the override compares all its bytes.
        internal virtual unsafe int __GetFieldHelper(int index, out MethodTable* mt)
        {
            mt = null;
            return UseFastHelper;
        }

        public override unsafe bool Equals(object obj)
        {
            if (obj == null)
                return false;
            object self = this;
            var type = MethodTable.OfObject(self);
            if (type != MethodTable.OfObject(obj))
                return false;

            var a = Data(self);
            var b = Data(obj);
            var fields = __GetFieldHelper(GetNumFields, out _);
            if (fields < 0)
            {
                var bytes = fields == UseFastHelper ? type->ValueTypeSize : (uint)-fields;
                for (uint i = 0; i < bytes; i++)
                {
                    if (a[i] != b[i])
                        return false;
                }

                return true;
            }

            for (var i = 0; i < fields; i++)
            {
                var offset = __GetFieldHelper(i, out var fieldType);
                var mine = Field(a + offset, fieldType);
                var theirs = Field(b + offset, fieldType);
                if (mine == null ? theirs != null : !mine.Equals(theirs))
                    return false;
            }

            return true;
        }

        public override unsafe int GetHashCode()
        {
            object self = this;
            var type = MethodTable.OfObject(self);
            var data = Data(self);
            var fields = __GetFieldHelper(GetNumFields, out _);
            uint hash = 2166136261;
            if (fields < 0)
            {
                var bytes = fields == UseFastHelper ? type->ValueTypeSize : (uint)-fields;
                for (uint i = 0; i < bytes; i++)
                    hash = (hash ^ data[i]) * 16777619;
                return (int)hash;
            }

            for (var i = 0; i < fields; i++)
            {
                var offset = __GetFieldHelper(i, out var fieldType);
                var field = Field(data + offset, fieldType);
                hash = (hash ^ (uint)(field == null ? 0 : field.GetHashCode())) * 16777619;
            }

            return (int)hash;
        }

        public override string ToString() => "System.ValueType";

        private static unsafe byte* Data(object boxed) => (byte*)Unsafe.As<object, nint>(ref boxed) + sizeof(nint);

        // A field as an object: a reference field as it is, a value-type field boxed.
        private static unsafe object Field(byte* address, MethodTable* type)
        {
            if (!type->IsValueType)
                return Unsafe.As<nint, object>(ref *(nint*)address);
            return RuntimeExports.RhBox(type, ref *address);
        }
    }
}
