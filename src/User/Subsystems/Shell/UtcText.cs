#nullable enable
namespace DotKernel.ShellSubsystem
{
    /// <summary>Unix time as <c>2026-12-22 10:11:12 UTC</c> (#149), in the proleptic Gregorian calendar. Pure: tested on the host.</summary>
    internal static class UtcText
    {
        /// <summary>Of every text until the year 9999.</summary>
        public const int Length = 23;

        private const ulong NanosecondsPerSecond = 1_000_000_000;
        private const ulong SecondsPerDay = 86400;

        // The calendar repeats every 400 years. Years are counted from 1 March, so a leap day ends one, and day 0 is
        // 0000-03-01, this many days before 1970-01-01.
        private const ulong DaysPerEra = 146097;
        private const ulong DaysToEpoch = 719468;

        public static string Format(ulong unixNanoseconds)
        {
            var seconds = unixNanoseconds / NanosecondsPerSecond;
            var ofDay = seconds % SecondsPerDay;
            Date(seconds / SecondsPerDay, out var year, out var month, out var day);
            return Digits(year, 4) + "-" + Digits(month, 2) + "-" + Digits(day, 2) + " "
                + Digits(ofDay / 3600, 2) + ":" + Digits(ofDay / 60 % 60, 2) + ":" + Digits(ofDay % 60, 2) + " UTC";
        }

        private static void Date(ulong unixDays, out ulong year, out ulong month, out ulong day)
        {
            var days = unixDays + DaysToEpoch;
            var era = days / DaysPerEra;
            var ofEra = days % DaysPerEra;
            var yearOfEra = (ofEra - ofEra / 1460 + ofEra / 36524 - ofEra / 146096) / 365;
            var ofYear = ofEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100);
            var fromMarch = (5 * ofYear + 2) / 153;      // months of 31, 30, 31, 30, 31 days, twice, then the rest
            day = ofYear - (153 * fromMarch + 2) / 5 + 1;
            month = fromMarch < 10 ? fromMarch + 3 : fromMarch - 9;
            year = yearOfEra + era * 400 + (month <= 2 ? 1UL : 0);
        }

        private static string Digits(ulong value, int width)
        {
            var text = value.ToString();
            while (text.Length < width)
                text = "0" + text;
            return text;
        }
    }
}
