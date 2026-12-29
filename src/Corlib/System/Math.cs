using Internal.Runtime.CompilerHelpers;

namespace System
{
    public static class Math
    {
        public static uint Min(uint left, uint right) => left < right ? left : right;

        public static int Min(int left, int right) => left < right ? left : right;

        public static long Min(long left, long right) => left < right ? left : right;

        public static ulong Min(ulong left, ulong right) => left < right ? left : right;

        // ILC calls these by name for checked floating-point to integer conversions. They fail fast: the
        // kernel uses no floating point (its FP state is not saved on traps until M4), and the user runtime
        // (M8) brings the range checks.
        internal static int ConvertToInt32Checked(double value) => FailFast.NotImplemented<int>();
        internal static uint ConvertToUInt32Checked(double value) => FailFast.NotImplemented<uint>();
        internal static long ConvertToInt64Checked(double value) => FailFast.NotImplemented<long>();
        internal static ulong ConvertToUInt64Checked(double value) => FailFast.NotImplemented<ulong>();

        public static int Max(int left, int right) => left > right ? left : right;

        public static long Max(long left, long right) => left > right ? left : right;
    }
}
