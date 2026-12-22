#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>Why a table did not load or an evaluation failed (#62). Firmware's bytecode is not trusted, so these are ordinary results.</summary>
    internal enum AmlError
    {
        None,
        BadTable,               // its header, length or checksum
        BadOpcode,
        BadName,
        Truncated,              // the code ended, or a length reaches past what holds it
        NotFound,
        AlreadyExists,
        OperandType,
        OperandValue,
        TargetType,
        Uninitialized,          // a local or argument nothing was stored in
        UninitializedElement,   // a package element nothing was stored in
        BufferLimit,
        PackageLimit,
        StringLimit,
        RegionLimit,
        RegisterLimit,          // a bank or an index that its register cannot hold
        NoEndTag,               // a resource template without its end
        DivideByZero,
        NumericOverflow,
        MutexOrder,
        MutexNotAcquired,
        NotOwner,
        CallDepth,
        Nesting,
        LoopTimeout,
        Deadline,               // the whole evaluation took too long
        TooLarge,
        NoHandler,              // nothing gives access to that kind of region
        Refused,                // the host refused the access
        NoAnswer,               // no device answered
    }

    internal static class AmlErrors
    {
        /// <summary>The error in words, for the log.</summary>
        public static string Describe(AmlError error) => error switch
        {
            AmlError.None => "no error",
            AmlError.BadTable => "not a valid table",
            AmlError.BadOpcode => "an opcode that is unknown or out of place",
            AmlError.BadName => "a malformed name",
            AmlError.Truncated => "code that ends too early",
            AmlError.NotFound => "a name that does not exist",
            AmlError.AlreadyExists => "a name that exists already",
            AmlError.OperandType => "an operand of the wrong type",
            AmlError.OperandValue => "an operand out of range",
            AmlError.TargetType => "a target that cannot be stored to",
            AmlError.Uninitialized => "a value never set",
            AmlError.UninitializedElement => "a package element never set",
            AmlError.BufferLimit => "past the end of a buffer",
            AmlError.PackageLimit => "past the end of a package",
            AmlError.StringLimit => "past the end of a string",
            AmlError.RegionLimit => "past the end of a region",
            AmlError.RegisterLimit => "a bank or index too large for its register",
            AmlError.NoEndTag => "a resource template without an end tag",
            AmlError.DivideByZero => "a division by zero",
            AmlError.NumericOverflow => "a number that does not fit",
            AmlError.MutexOrder => "a mutex out of order",
            AmlError.MutexNotAcquired => "a mutex nobody holds",
            AmlError.NotOwner => "a mutex another evaluation holds",
            AmlError.CallDepth => "too many nested calls",
            AmlError.Nesting => "terms nested too deep",
            AmlError.LoopTimeout => "a loop that does not end",
            AmlError.Deadline => "it took too long",
            AmlError.TooLarge => "an object too large",
            AmlError.NoHandler => "no access to that kind of region",
            AmlError.NoAnswer => "a register that no device answers at",
            _ => "the access was refused",
        };
    }
}
