namespace System.Runtime.CompilerServices
{
    public static class RuntimeHelpers
    {
        public static unsafe int OffsetToStringData => sizeof(IntPtr) + sizeof(int);

        // The JIT expands this intrinsic per instantiation. The body is the fallback if it ever does not,
        // and answers conservatively: callers treat "true" as the restrictive case.
        [Intrinsic]
        public static bool IsReferenceOrContainsReferences<T>() => true;
    }
}
