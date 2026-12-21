using DotKernel.Drivers;

namespace DotKernel.Drivers.CmosRtc
{
    /// <summary>
    /// The PC's CMOS clock (#55; Motorola MC146818A data sheet), through its index port (offset 0) and data port
    /// (offset 1). A read waits out an update in progress, then reads until two reads agree, so it never returns a time
    /// torn by an update; it decodes BCD or binary, and 12 or 24 hours, as status register B says.
    /// </summary>
    internal sealed class CmosClock
    {
        private const byte Seconds = 0x00;
        private const byte Minutes = 0x02;
        private const byte Hours = 0x04;
        private const byte Day = 0x07;
        private const byte Month = 0x08;
        private const byte Year = 0x09;
        private const byte StatusA = 0x0A;
        private const byte StatusB = 0x0B;
        private const byte Century = 0x32;                // where PCs and QEMU keep it (the FADT's CENTURY field)
        private const byte UpdateInProgress = 0x80;
        private const byte Binary = 0x04;
        private const byte TwentyFourHour = 0x02;
        private const byte Afternoon = 0x80;

        /// <summary>How many times a read waits for an update to end, or retries, before failing.</summary>
        public const int MaxTries = 1000;

        private readonly RegisterBlock _ports;

        public CmosClock(RegisterBlock ports) => _ports = ports;

        /// <summary>Seconds since 1970-01-01 UTC, the CMOS clock being kept in UTC; false if it never settles or is invalid.</summary>
        public bool TryRead(out ulong unixSeconds)
        {
            unixSeconds = 0;
            for (var attempt = 0; attempt < MaxTries; attempt++)
            {
                if (!TryReadOnce(out var first) || !TryReadOnce(out var second))
                    return false;
                if (first.Equals(second))
                    return Decode(first, Register(StatusB), out unixSeconds);
            }

            return false;
        }

        /// <summary>Turns raw register values into seconds since the epoch.</summary>
        public static bool Decode(Raw raw, byte statusB, out ulong unixSeconds)
        {
            unixSeconds = 0;
            var binary = (statusB & Binary) != 0;
            var hourBits = raw.Hour;
            var afternoon = (statusB & TwentyFourHour) == 0 && (hourBits & Afternoon) != 0;
            hourBits &= 0x7F;
            uint second = Number(raw.Second, binary), minute = Number(raw.Minute, binary), hour = Number(hourBits, binary);
            uint day = Number(raw.Day, binary), month = Number(raw.Month, binary), year = Number(raw.Year, binary);
            var century = Number(raw.Century, binary);
            if ((statusB & TwentyFourHour) == 0)
                hour = hour % 12 + (afternoon ? 12u : 0u);
            year += century >= 19 && century <= 30 ? century * 100 : 2000;
            if (second > 59 || minute > 59 || hour > 23 || month < 1 || month > 12 || day < 1 || day > CivilTime.DaysInMonth(year, month))
                return false;
            unixSeconds = CivilTime.ToUnixSeconds(year, month, day, hour, minute, second);
            return true;
        }

        private bool TryReadOnce(out Raw raw)
        {
            raw = default;
            var waited = 0;
            while ((Register(StatusA) & UpdateInProgress) != 0)
            {
                if (++waited >= MaxTries)
                    return false;
            }

            raw = new Raw(Register(Seconds), Register(Minutes), Register(Hours), Register(Day), Register(Month), Register(Year), Register(Century));
            return true;
        }

        private byte Register(byte index)
        {
            _ports.Write8(0, index);
            return _ports.Read8(1);
        }

        private static uint Number(byte value, bool binary) => binary ? value : (uint)(value >> 4) * 10 + (uint)(value & 0x0F);

        /// <summary>The clock's registers as read.</summary>
        public readonly struct Raw
        {
            public Raw(byte second, byte minute, byte hour, byte day, byte month, byte year, byte century)
            {
                Second = second;
                Minute = minute;
                Hour = hour;
                Day = day;
                Month = month;
                Year = year;
                Century = century;
            }

            public byte Second { get; }

            public byte Minute { get; }

            public byte Hour { get; }

            public byte Day { get; }

            public byte Month { get; }

            public byte Year { get; }

            public byte Century { get; }

            public bool Equals(Raw other) => Second == other.Second && Minute == other.Minute && Hour == other.Hour && Day == other.Day
                && Month == other.Month && Year == other.Year && Century == other.Century;
        }
    }

    /// <summary>The proleptic Gregorian calendar, as days and seconds since 1970-01-01 (H. Hinnant, "chrono-Compatible Low-Level Date Algorithms").</summary>
    internal static class CivilTime
    {
        public static ulong ToUnixSeconds(uint year, uint month, uint day, uint hour, uint minute, uint second) =>
            (ulong)DaysFromCivil(year, month, day) * 86400 + hour * 3600UL + minute * 60UL + second;

        /// <summary>Days from 1970-01-01 to the date, for years from 1970.</summary>
        public static long DaysFromCivil(uint year, uint month, uint day)
        {
            long y = month <= 2 ? year - 1 : year;
            var era = y / 400;
            var yearOfEra = y - era * 400;
            var shiftedMonth = month > 2 ? month - 3 : month + 9;
            var dayOfYear = (153 * shiftedMonth + 2) / 5 + day - 1;
            var dayOfEra = yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear;
            return era * 146097 + dayOfEra - 719468;
        }

        public static uint DaysInMonth(uint year, uint month)
        {
            if (month == 2)
                return year % 4 == 0 && (year % 100 != 0 || year % 400 == 0) ? 29u : 28u;
            return month == 4 || month == 6 || month == 9 || month == 11 ? 30u : 31u;
        }
    }
}
