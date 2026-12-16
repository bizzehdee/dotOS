namespace System
{
    // The concrete Type the JIT's cast and delegate code paths refer to. Reflection itself is out of
    // scope for the kernel; this exists so ILC can resolve the type.
    internal sealed class RuntimeType : Type
    {
    }
}
