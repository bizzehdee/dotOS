using DotKernel.Core.Sync;

namespace DotKernel.Core.Debug
{
    // Text output on the early serial console, for boot messages and panics. Writes lines ending in
    // CR LF and replaces anything outside ASCII with '?', since the console is a plain serial port.
    // Once per-CPU data exists (#24), a thread's text collects in its own line buffer and goes out a whole
    // line at a time under the console lock; interrupt handlers and panics write straight through.
    internal static unsafe class KernelLog
    {
        private const int PanicLockAttempts = 1_000_000;

        private static SpinLock s_console;
        private static bool s_buffered;
        private static bool s_unbuffered;

        // Console left an unfinished line on the port (WriteRaw): the next log line starts below it.
        private static bool s_rawOpen;
        private const int RawChunk = 16;

        /// <summary>From the per-CPU set-up on: lines are buffered per thread.</summary>
        public static void StartBuffering() => s_buffered = true;

        /// <summary>For a panic: everything from here goes straight out, so the report survives whatever state the CPU is in.</summary>
        public static void StopBuffering() => s_unbuffered = true;

        public static void WriteLine(string text)
        {
            Write(text);
            WriteLine();
        }

        public static void WriteLine()
        {
            Put((byte)'\r');
            Put((byte)'\n');
        }

        public static void Write(string text)
        {
            for (var i = 0; i < text.Length; i++)
                Put(text[i] < 0x80 ? (byte)text[i] : (byte)'?');
        }

        // Text held as bytes, such as a symbol name; anything outside printable ASCII becomes '?'.
        public static unsafe void WriteAscii(byte* text, int length)
        {
            for (var i = 0; i < length; i++)
                Put(text[i] >= 0x20 && text[i] < 0x7F ? text[i] : (byte)'?');
        }

        // "0x" and at least `digits` lowercase hex digits, zero-padded; more when the value needs them.
        public static void WriteHex(ulong value, int digits)
        {
            Put((byte)'0');
            Put((byte)'x');
            var significant = 1;
            while (significant < 16 && (value >> (significant * 4)) != 0)
                significant++;
            for (var i = significant > digits ? significant : digits; i > 0; i--)
            {
                var nibble = (int)(value >> ((i - 1) * 4)) & 0xF;
                Put((byte)(nibble < 10 ? '0' + nibble : 'a' + nibble - 10));
            }
        }

        public static void WriteDecimal(ulong value)
        {
            ulong divisor = 1;
            while (value / divisor >= 10)
                divisor *= 10;
            for (; divisor > 0; divisor /= 10)
                Put((byte)('0' + (int)(value / divisor % 10)));
        }

        // A frequency in the largest of Hz, kHz, MHz or GHz that gives at least 1, with two decimals,
        // rounded down: 3579545 is "3.57 MHz".
        public static void WriteFrequency(ulong hertz)
        {
            const ulong Kilo = 1000, Mega = Kilo * 1000, Giga = Mega * 1000;
            var unit = hertz >= Giga ? Giga : hertz >= Mega ? Mega : hertz >= Kilo ? Kilo : 1;
            WriteDecimal(hertz / unit);
            if (unit > 1)
            {
                var hundredths = hertz % unit * 100 / unit;
                Put((byte)'.');
                Put((byte)('0' + (int)(hundredths / 10)));
                Put((byte)('0' + (int)(hundredths % 10)));
            }

            Write(unit == Giga ? " GHz" : unit == Mega ? " MHz" : unit == Kilo ? " kHz" : " Hz");
        }

        // The size in the largest of bytes, KiB, MiB or GiB that gives at least 1, rounded down.
        public static void WriteSize(ulong bytes)
        {
            const ulong KiB = 1024, MiB = KiB * 1024, GiB = MiB * 1024;
            if (bytes >= GiB)
                WriteSize(bytes / GiB, " GiB");
            else if (bytes >= MiB)
                WriteSize(bytes / MiB, " MiB");
            else if (bytes >= KiB)
                WriteSize(bytes / KiB, " KiB");
            else
                WriteSize(bytes, " bytes");
        }

        private static void WriteSize(ulong amount, string unit)
        {
            WriteDecimal(amount);
            Write(unit);
        }
    

        /// <summary>
        /// The Console subsystem's bytes (#149, SerialWrite), as they are: on the port only, never in the log ring, since they
        /// are what a person types and reads. A few at a time, so interrupts are not masked for long.
        /// </summary>
        public static void WriteRaw(byte* bytes, int length)
        {
            for (var at = 0; at < length;)
            {
                var end = length - at > RawChunk ? at + RawChunk : length;
                var state = SpinLock.Acquire(ref s_console);
                for (; at < end; at++)
                    HalPlatform.ConsoleWrite(bytes[at]);
                s_rawOpen = bytes[at - 1] != (byte)'\n';
                SpinLock.Release(ref s_console, state);
            }
        }

        // Under the console lock, or in a panic without it.
        private static void EndRawLine()
        {
            if (!s_rawOpen)
                return;
            s_rawOpen = false;
            HalPlatform.ConsoleWrite((byte)'\r');
            HalPlatform.ConsoleWrite((byte)'\n');
        }

        private static void Put(byte value)
        {
            if (!s_buffered)
            {
                LogRing.Append(value);
                HalPlatform.ConsoleWrite(value);
                return;
            }

            var state = HalCpu.SaveAndDisableInterrupts();
            var local = HalCpu.CpuLocal;
            var line = (LogLine*)local->LogLine;
            if (line == null || local->InterruptDepth != 0 || s_unbuffered)
            {
                WriteDirect(value);
            }
            else
            {
                line->Bytes[line->Length++] = value;
                if (value == (byte)'\n' || line->Length == LogLine.Capacity)
                    Flush(line);
            }

            HalCpu.RestoreInterrupts(state);
        }

        // Interrupts are masked.
        private static void Flush(LogLine* line)
        {
            SpinLock.AcquireMasked(ref s_console);
            EndRawLine();
            for (var i = 0; i < line->Length; i++)
            {
                LogRing.Append(line->Bytes[i]);
                HalPlatform.ConsoleWrite(line->Bytes[i]);
            }
            SpinLock.ReleaseMasked(ref s_console);
            line->Length = 0;
        }

        // A panic may come from a CPU that holds the console lock (a fault while writing), so it waits a
        // bounded time and then writes anyway.
        private static void WriteDirect(byte value)
        {
            LogRing.Append(value);
            for (var i = 0; i < PanicLockAttempts; i++)
            {
                if (SpinLock.TryAcquire(ref s_console, out var state))
                {
                    EndRawLine();
                    HalPlatform.ConsoleWrite(value);
                    SpinLock.Release(ref s_console, state);
                    return;
                }

                HalCpu.SpinWaitHint();
            }

            HalPlatform.ConsoleWrite(value);
        }
    }
}
