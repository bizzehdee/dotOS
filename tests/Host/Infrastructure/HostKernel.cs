namespace DotKernel.Core;

/// <summary>The kernel's explicit free (Core/Kernel.cs) for code compiled into the host tests: the GC owns memory here.</summary>
internal static class Kernel
{
    public static void Free(object obj)
    {
    }
}
