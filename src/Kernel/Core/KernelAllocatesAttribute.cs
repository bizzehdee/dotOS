using System;

namespace DotKernel.Core
{
    // Marks a method, constructor or type that may allocate on the kernel heap (plan §21, "Kernel
    // allocation sites"). tools/Analyzers rejects any allocating expression in the kernel outside one, so
    // every allocation site is visible in the code and reviewed.
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
    internal sealed class KernelAllocatesAttribute : Attribute
    {
    }
}
