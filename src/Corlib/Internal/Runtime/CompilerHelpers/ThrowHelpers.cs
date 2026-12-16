namespace Internal.Runtime.CompilerHelpers
{
    // ILC calls these by name when generated code must raise an exception (bounds checks, null
    // dereferences, overflow, division by zero). There is no exception dispatch yet, so each one fails fast.
    internal static class ThrowHelpers
    {
        public static void ThrowOverflowException() => FailFast.Now();
        public static void ThrowIndexOutOfRangeException() => FailFast.Now();
        public static void ThrowNullReferenceException() => FailFast.Now();
        public static void ThrowDivideByZeroException() => FailFast.Now();
        public static void ThrowArgumentOutOfRangeException() => FailFast.Now();
        public static void ThrowArgumentException() => FailFast.Now();
        public static void ThrowPlatformNotSupportedException() => FailFast.Now();
        public static void ThrowNotImplementedException() => FailFast.Now();
        public static void ThrowArrayTypeMismatchException() => FailFast.Now();
    }
}
