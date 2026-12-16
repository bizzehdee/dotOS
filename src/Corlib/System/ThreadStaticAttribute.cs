namespace System
{
    // ILC gives fields with this attribute per-thread storage (ELF TLS on linux-* targets). The kernel
    // must not use it (plan M3); the user runtime will.
    [AttributeUsage(AttributeTargets.Field, Inherited = false)]
    public sealed class ThreadStaticAttribute : Attribute
    {
    }
}
