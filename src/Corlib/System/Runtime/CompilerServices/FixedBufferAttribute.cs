namespace System.Runtime.CompilerServices
{
    // The compiler marks a fixed-size buffer with these, and recognises one in another assembly by them (#45: the ABI's
    // structs now reach test programs from the runtime assembly).
    [AttributeUsage(AttributeTargets.Field, Inherited = false)]
    public sealed class FixedBufferAttribute : Attribute
    {
        public FixedBufferAttribute(Type elementType, int length)
        {
            ElementType = elementType;
            Length = length;
        }

        public Type ElementType { get; }

        public int Length { get; }
    }

    [AttributeUsage(AttributeTargets.Struct, Inherited = true)]
    public sealed class UnsafeValueTypeAttribute : Attribute
    {
    }
}
