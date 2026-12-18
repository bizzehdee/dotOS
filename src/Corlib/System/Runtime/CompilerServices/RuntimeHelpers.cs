namespace System.Runtime.CompilerServices
{
    public static class RuntimeHelpers
    {
        public static unsafe int OffsetToStringData => sizeof(IntPtr) + sizeof(int);

        // The JIT expands this intrinsic per instantiation. The body is the fallback if it ever does not,
        // and answers conservatively: callers treat "true" as the restrictive case.
        [Intrinsic]
        public static bool IsReferenceOrContainsReferences<T>() => true;

        // Always expanded by the JIT (unboxing stubs of shared generic structs, #44); the bodies never run.
        [Intrinsic]
        internal static unsafe void SetNextCallGenericContext(void* value) => Internal.Runtime.CompilerHelpers.FailFast.Now();

        [Intrinsic]
        internal static void SetNextCallAsyncContinuation(object value) => Internal.Runtime.CompilerHelpers.FailFast.Now();

        /// <summary>
        /// A hash of <paramref name="o"/>'s identity (#44): its address, mixed. Stable for the object's life, since no
        /// collector here moves objects.
        /// </summary>
        public static unsafe int GetHashCode(object o)
        {
            if (o == null)
                return 0;
            var address = (ulong)Unsafe.As<object, nint>(ref o);
            address ^= address >> 33;
            address *= 0xFF51_AFD7_ED55_8CCD;
            address ^= address >> 33;
            return (int)address;
        }
    }
}
