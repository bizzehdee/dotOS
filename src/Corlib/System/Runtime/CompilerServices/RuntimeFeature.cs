namespace System.Runtime.CompilerServices
{
    // The C# compiler enables language features that need runtime support only when the system module
    // declares the matching constant here.
    public static class RuntimeFeature
    {
        public const string ByRefFields = nameof(ByRefFields);
        // Interface methods with bodies; the kernel's dispatch resolves them from the dispatch map's default
        // entries (Kernel/Core/Rt/InterfaceResolution.cs).
        public const string DefaultImplementationsOfInterfaces = nameof(DefaultImplementationsOfInterfaces);
        public const string NumericIntPtr = nameof(NumericIntPtr);
        public const string UnmanagedSignatureCallingConvention = nameof(UnmanagedSignatureCallingConvention);
        // Lets interfaces declare static abstract members, which the HAL contracts are made of.
        public const string VirtualStaticsInInterfaces = nameof(VirtualStaticsInInterfaces);
    }
}
