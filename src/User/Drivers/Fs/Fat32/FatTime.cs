#nullable enable
namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>
    /// FAT's dates and times (#76): days since 1980 in 16 bits, and two-second steps in 16 more. FAT has no time zone; these are UTC.
    /// </summary>
    internal static class FatTime
    {
        private const ulong Second = 1_000_000_000;
        private const ulong DaySeconds = 86_400;
        private const uint FirstYear = 1980;
        private const uint LastYear = 2107;
        private const uint DaysTo1980 = 3652;

        /// <param name="nanoseconds">Since 1970; a time that FAT cannot say becomes the nearest it can.</param>
        /// <param name="date">0 for an unknown time, which is not a date.</param>
        /// <param name="hundredths">What <paramref name="time"/> leaves out, up to 199.</param>
        public static void ToFat(ulong nanoseconds, out uint date, out uint time, out byte hundredths)
        {
            date = time = 0;
            hundredths = 0;
            if (nanoseconds == 0)
                return;
            var seconds = nanoseconds / Second;
            var days = seconds / DaySeconds;
            if (days < DaysTo1980)
            {
                date = 1 << 5 | 1;
                return;
            }

            days -= DaysTo1980;
            var year = FirstYear;
            for (; year <= LastYear && days >= DaysIn(year); year++)
                days -= DaysIn(year);
            if (year > LastYear)
            {
                date = (LastYear - FirstYear) << 9 | 12 << 5 | 31;
                time = 23 << 11 | 59 << 5 | 29;
                hundredths = 199;
                return;
            }

            uint month = 1;
            for (; days >= DaysIn(year, month); month++)
                days -= DaysIn(year, month);
            var left = (uint)(seconds % DaySeconds);
            date = (year - FirstYear) << 9 | month << 5 | (uint)days + 1;
            time = left / 3600 << 11 | left / 60 % 60 << 5 | left % 60 / 2;
            hundredths = (byte)(left % 2 * 100 + (uint)(nanoseconds % Second / 10_000_000));
        }

        /// <returns>Nanoseconds since 1970; 0 for what is no date or time.</returns>
        public static ulong FromFat(uint date, uint time, byte hundredths = 0)
        {
            var year = FirstYear + (date >> 9);
            var month = date >> 5 & 15;
            var day = date & 31;
            uint hour = time >> 11, minute = time >> 5 & 63, second = (time & 31) * 2;
            if (month is 0 or > 12 || day == 0 || day > DaysIn(year, month) || hour > 23 || minute > 59 || second > 59)
                return 0;
            ulong days = DaysTo1980 + day - 1;
            for (var each = FirstYear; each < year; each++)
                days += DaysIn(each);
            for (uint each = 1; each < month; each++)
                days += DaysIn(year, each);
            var fraction = hundredths < 200 ? hundredths * 10_000_000UL : 0;
            return (days * DaySeconds + hour * 3600 + minute * 60 + second) * Second + fraction;
        }

        // From 1980 to 2107 every fourth year but 2100.
        private static bool IsLeap(uint year) => year % 4 == 0 && year != 2100;

        private static uint DaysIn(uint year) => IsLeap(year) ? 366u : 365;

        private static uint DaysIn(uint year, uint month) => month == 2 ? IsLeap(year) ? 29u : 28 : month is 4 or 6 or 9 or 11 ? 30u : 31;
    }
}
