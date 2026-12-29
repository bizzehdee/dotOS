#nullable enable
using System;

namespace DotKernel.TimeSubsystem
{
    internal enum SntpAnswer
    {
        /// <summary>It does not answer what was asked: whoever sent it may have guessed.</summary>
        NotOurs,

        /// <summary>The server does not know the time itself, or what it says cannot be.</summary>
        Useless,

        /// <summary>The server does not want to be asked.</summary>
        Refused,

        Time,
    }

    /// <summary>The messages of a time server and its clients (RFC 5905 §7.3, §14), all numbers with the highest byte first.</summary>
    internal static class SntpMessage
    {
        public const int Bytes = 48;

        private const byte Ask = 0x23;                      // version 4, from a client
        private const int KindMask = 7;
        private const int FromServer = 4;
        private const int NotSynchronized = 3;              // in the two highest bits
        private const int LevelAt = 1;
        private const int MostLevel = 15;
        private const int CodeAt = 12;
        private const int EchoAt = 24;
        private const int ReceivedAt = 32;
        private const int SentAt = 40;
        private const ulong Second = 1_000_000_000;

        // From 1900 to 1970, and where the numbers begin again in 2036.
        private const ulong SecondsBefore1970 = 2_208_988_800;
        private const uint BeforeFirstEraEnds = 0x80000000;
        private const ulong EraSeconds = 1UL << 32;

        /// <summary>2026-01-01: no server that knows the time says that it is earlier.</summary>
        private const ulong Earliest = 1_767_225_600 * Second;

        /// <summary>Its only content is a random number, where others say what their clock shows.</summary>
        public static void Write(Span<byte> to, ulong number)
        {
            to.Clear();
            to[0] = Ask;
            for (var i = 0; i < sizeof(ulong); i++)
                to[SentAt + i] = (byte)(number >> (56 - (8 * i)));
        }

        /// <param name="number">What the question had.</param>
        /// <param name="nanoseconds">From when it was sent until this came.</param>
        /// <param name="unixNanoseconds">What time it was when this came; wrong by half of the way there and back at most, if the server is right.</param>
        public static SntpAnswer Read(ReadOnlySpan<byte> message, ulong number, ulong nanoseconds, out ulong unixNanoseconds)
        {
            unixNanoseconds = 0;
            if (message.Length < Bytes || (message[0] & KindMask) != FromServer || Read64(message, EchoAt) != number)
                return SntpAnswer.NotOurs;
            var level = message[LevelAt];
            if (level == 0)
                return IsRefusal((uint)(Read64(message, CodeAt) >> 32)) ? SntpAnswer.Refused : SntpAnswer.Useless;
            var sent = Read64(message, SentAt);
            if (level > MostLevel || message[0] >> 6 == NotSynchronized || sent == 0)
                return SntpAnswer.Useless;
            var received = ToUnix(Read64(message, ReceivedAt));
            var left = ToUnix(sent);
            // The server had it for a part of that time, by its own clock.
            if (left < Earliest || left < received || left - received > nanoseconds)
                return SntpAnswer.Useless;
            unixNanoseconds = left + ((nanoseconds - (left - received)) / 2);
            return SntpAnswer.Time;
        }

        // DENY, RSTR and RATE (§7.4).
        private static bool IsRefusal(uint code) => code is 0x44454E59 or 0x52535452 or 0x52415445;

        private static ulong ToUnix(ulong time)
        {
            var seconds = time >> 32;
            var since1970 = seconds >= BeforeFirstEraEnds ? seconds - SecondsBefore1970 : seconds + EraSeconds - SecondsBefore1970;
            return (since1970 * Second) + (((time & uint.MaxValue) * Second) >> 32);
        }

        private static ulong Read64(ReadOnlySpan<byte> from, int at)
        {
            ulong value = 0;
            for (var i = 0; i < sizeof(ulong); i++)
                value = (value << 8) | from[at + i];
            return value;
        }
    }
}
