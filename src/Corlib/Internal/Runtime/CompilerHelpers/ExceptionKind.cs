namespace Internal.Runtime.CompilerHelpers
{
    /// <summary>
    /// What goes wrong in the class library (#120). It is shared with the kernel, which has no exceptions and stops there, so that the library names the exception and the runtime makes it
    /// (<c>dk_fail</c>).
    /// </summary>
    internal enum ExceptionKind
    {
        /// <summary>A state that the runtime cannot go on from. Ends the program.</summary>
        Fatal = 0,
        Argument,
        ArgumentNull,
        ArgumentOutOfRange,
        InvalidOperation,
        NotSupported,
        PlatformNotSupported,
        NotImplemented,
        IndexOutOfRange,
        Format,
        Overflow,
        DivideByZero,
        InvalidCast,
        ArrayTypeMismatch,
        NullReference,
        OutOfMemory,
        KeyNotFound,
    }
}
