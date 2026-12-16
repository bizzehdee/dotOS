using Internal.Runtime.CompilerHelpers;

namespace System
{
    public static class Math
    {
        // ILC calls these by name for checked floating-point to integer conversions. They fail fast until
        // the runtime helpers task (M3) implements the range checks.
        internal static int ConvertToInt32Checked(double value) => FailFast.NotImplemented<int>();
        internal static uint ConvertToUInt32Checked(double value) => FailFast.NotImplemented<uint>();
        internal static long ConvertToInt64Checked(double value) => FailFast.NotImplemented<long>();
        internal static ulong ConvertToUInt64Checked(double value) => FailFast.NotImplemented<ulong>();
    }
}
