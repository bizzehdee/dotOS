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

        // The body ILC gives an inline array's injected __GetFieldHelper (#44): such structs have no default equality.
        public static void ThrowNotSupportedInlineArrayEqualsGetHashCode() => FailFast.Now();

        // ILC calls these from the body it gives a method it cannot compile (a missing type, member or
        // assembly). Their presence lets ILC report the real cause (error IL1005, which still fails the
        // build) instead of only naming the missing helper. ILC checks the parameter count; `id` is its
        // ExceptionStringID, an int-backed enum. Signatures follow the NativeAOT runtime's ThrowHelpers.
        public static void ThrowBadImageFormatException(int id) => FailFast.Now();
        public static void ThrowTypeLoadException(int id, string className, string typeName) => FailFast.Now();
        public static void ThrowTypeLoadExceptionWithArgument(int id, string className, string typeName, string messageArg) => FailFast.Now();
        public static void ThrowMissingMethodException(int id, string methodName) => FailFast.Now();
        public static void ThrowMissingFieldException(int id, string fieldName) => FailFast.Now();
        public static void ThrowFileNotFoundException(int id, string fileName) => FailFast.Now();
        public static void ThrowInvalidProgramException(int id) => FailFast.Now();
        public static void ThrowInvalidProgramExceptionWithArgument(int id, string methodName) => FailFast.Now();
        public static void ThrowMarshalDirectiveException(int id) => FailFast.Now();
    }
}
