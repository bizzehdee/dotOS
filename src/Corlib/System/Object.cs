using System.Runtime.CompilerServices;

namespace System
{
    public class Object
    {
        // Every object starts with a pointer to its MethodTable; ILC lays objects out on that assumption.
#pragma warning disable CS0169
        // The runtime's field name: ILC loads it by name in the unboxing stubs of shared generic structs (#44).
        private IntPtr m_pEEType;
#pragma warning restore CS0169

        /// <summary>Reference equality, unless a type overrides it (#44).</summary>
        public virtual bool Equals(object obj) => this == obj;

        /// <summary>A hash of the object's identity: its address, which never changes, since the collector does not move objects.</summary>
        public virtual int GetHashCode() => RuntimeHelpers.GetHashCode(this);

        /// <summary>Type names are not kept in the image (no reflection data), so the default says only that it is an object.</summary>
        public virtual string ToString() => "System.Object";

        public static bool ReferenceEquals(object objA, object objB) => objA == objB;

        public static bool Equals(object objA, object objB)
        {
            if (objA == objB)
                return true;
            if (objA == null || objB == null)
                return false;
            return objA.Equals(objB);
        }
    }
}
