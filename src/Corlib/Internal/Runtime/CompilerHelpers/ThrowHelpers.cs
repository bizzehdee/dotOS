namespace Internal.Runtime.CompilerHelpers
{
    // ILC calls these by name when generated code must raise an exception (bounds checks, null
    // dereferences, overflow, division by zero). A reason of null leaves the exception its own message.
    internal static class ThrowHelpers
    {
        public static void ThrowOverflowException() => FailFast.Because(ExceptionKind.Overflow, null);
        public static void ThrowIndexOutOfRangeException() => FailFast.Because(ExceptionKind.IndexOutOfRange, null);
        public static void ThrowNullReferenceException() => FailFast.Because(ExceptionKind.NullReference, null);
        public static void ThrowDivideByZeroException() => FailFast.Because(ExceptionKind.DivideByZero, null);
        public static void ThrowArgumentOutOfRangeException() => FailFast.Because(ExceptionKind.ArgumentOutOfRange, null);
        public static void ThrowArgumentException() => FailFast.Because(ExceptionKind.Argument, null);
        public static void ThrowPlatformNotSupportedException() => FailFast.Because(ExceptionKind.PlatformNotSupported, null);
        public static void ThrowNotImplementedException() => FailFast.Because(ExceptionKind.NotImplemented, null);
        public static void ThrowArrayTypeMismatchException() => FailFast.Because(ExceptionKind.ArrayTypeMismatch, null);

        // The body ILC gives an inline array's injected __GetFieldHelper (#44): such structs have no default equality.
        public static void ThrowNotSupportedInlineArrayEqualsGetHashCode() => FailFast.Because(ExceptionKind.NotSupported, null);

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
