namespace System.Runtime.CompilerServices
{
    // ILC replaces the bodies of these [Intrinsic] methods with IL of its own (UnsafeIntrinsics), matching
    // them by type and method name. The `throw null` bodies are never compiled; if one ever were, the
    // unresolved RhpThrowEx would fail the kernel link rather than misbehave at run time.
    // Hands out unchecked memory: internal in the safe surface (#45), so safe code cannot reach it.
#if SAFE_SURFACE
    internal static unsafe class Unsafe
#else
    public static unsafe class Unsafe
#endif
    {
        [Intrinsic]
        public static void* AsPointer<T>(ref T value) => throw null;

        [Intrinsic]
        public static ref T AsRef<T>(void* source) => throw null;

        // ILC replaces AsRef's body by name (UnsafeIntrinsics.cs): the reference is returned as is (#44, a string's chars).
        [Intrinsic]
        public static ref T AsRef<T>(in T source) => throw null;

        [Intrinsic]
        public static T As<T>(object o) where T : class => throw null;

        [Intrinsic]
        public static ref TTo As<TFrom, TTo>(ref TFrom source) => throw null;

        [Intrinsic]
        public static ref T Add<T>(ref T source, int elementOffset) => throw null;

        [Intrinsic]
        public static ref T Add<T>(ref T source, nint elementOffset) => throw null;

        [Intrinsic]
        public static ref T AddByteOffset<T>(ref T source, nuint byteOffset) => throw null;

        [Intrinsic]
        public static int SizeOf<T>() => throw null;

        [Intrinsic]
        public static bool AreSame<T>(ref T left, ref T right) => throw null;

        [Intrinsic]
        public static bool IsAddressLessThan<T>(ref T left, ref T right) => throw null;

        [Intrinsic]
        public static ref T NullRef<T>() => throw null;

        [Intrinsic]
        public static bool IsNullRef<T>(ref T source) => throw null;
    }
}
