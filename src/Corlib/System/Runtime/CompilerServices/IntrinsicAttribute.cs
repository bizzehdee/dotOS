namespace System.Runtime.CompilerServices
{
    // Marks methods and types that ILC or the JIT recognise by name and implement themselves.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Field, Inherited = false)]
    internal sealed class IntrinsicAttribute : Attribute
    {
    }
}
