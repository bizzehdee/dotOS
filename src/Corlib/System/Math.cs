using Internal.Runtime.CompilerHelpers;

namespace System
{
    public static class Math
    {
        private const double TwoTo63 = 9223372036854775808.0;

        public static uint Min(uint left, uint right) => left < right ? left : right;

        public static int Min(int left, int right) => left < right ? left : right;

        public static long Min(long left, long right) => left < right ? left : right;

        public static ulong Min(ulong left, ulong right) => left < right ? left : right;

        // ILC calls these by name for checked conversions from floating point (#121). What is after the point is cut off first, so that -0.9 is
        // still an unsigned number. A NaN is in no range.
        internal static int ConvertToInt32Checked(double value) => value > -2147483649.0 && value < 2147483648.0 ? (int)value : OutOfRange<int>();

        internal static uint ConvertToUInt32Checked(double value) => value > -1.0 && value < 4294967296.0 ? (uint)(long)value : OutOfRange<uint>();

        internal static long ConvertToInt64Checked(double value) => value >= -TwoTo63 && value < TwoTo63 ? (long)value : OutOfRange<long>();

        internal static ulong ConvertToUInt64Checked(double value)
        {
            if (!(value > -1.0 && value < 2 * TwoTo63))
                return OutOfRange<ulong>();
            return value < TwoTo63 ? (ulong)(long)value : (ulong)(long)(value - TwoTo63) | 1UL << 63;
        }

        private static T OutOfRange<T>() => FailFast.Because<T>(ExceptionKind.Overflow, "a number is out of the range of the integer type");

        public static int Max(int left, int right) => left > right ? left : right;

        public static long Max(long left, long right) => left > right ? left : right;
    }
}
