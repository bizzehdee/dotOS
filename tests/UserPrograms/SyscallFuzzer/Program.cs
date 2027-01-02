using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.SyscallFuzzer
{
    /// <summary>
    /// Makes random syscalls (#32). Its argument is "&lt;seed&gt; &lt;calls&gt;" in decimal. Each call's number is a defined
    /// call other than ThreadExit, an undefined one, one far beyond the table or one of 2^63 and up, and each of its six
    /// arguments a random word, null, a small value, a kernel address, a value near the edge of a user half, a pointer
    /// into this program's own stack, or a length around DebugPrint's limit. It counts the statuses and prints them,
    /// and exits with 0 when every status was a defined one, 1 otherwise. The kernel must survive all of it.
    /// </summary>
    internal static unsafe class Program
    {
        // Every status the ABI defines (Ok .. DeviceRemoved, #57); anything above is "other".
        private const ulong StatusCount = (ulong)Status.DeviceRemoved + 1;

        // The longest FutexWait it makes: a word it waits on is never woken (#41).
        private const ulong FutexTimeout = 1_000_000;

        private static ulong s_state;

        // Every defined call but ThreadExit and ProcessExit (#44), which would end the run, and ThreadStart, which would run a
        // thread it created at a random address in its own process, whose fault would end the run too (#115).
        private static readonly ulong[] s_calls =
        [
            1, 2, 4, 5, 10, 11, 12, 13, 20, 21, 22, 23, 24, 25, 26, 30, 31, 32, 33, 34, 35,
            40, 41, 43, 44, 45, 46, 50, 51, 55, 56, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 78, 79, 80, 81, 82, 83, 91, 92, 93,
        ];

        private static int Main()
        {
            var position = 0;
            var seed = ReadNumber(ref position);
            var calls = ReadNumber(ref position);
            s_state = seed == 0 ? 0x9E37_79B9_7F4A_7C15 : seed;

            var counts = stackalloc ulong[(int)StatusCount + 1];
            var scratch = stackalloc byte[1024];
            var registers = stackalloc ulong[7];
            for (ulong i = 0; i < calls; i++)
            {
                registers[0] = PickNumber();
                for (var a = 1; a <= 6; a++)
                    registers[a] = PickArgument(scratch);
                NeverWait(registers);
                var status = (ulong)Syscalls.Raw(registers);
                counts[status < StatusCount ? status : StatusCount]++;
            }

            Report(seed, calls, counts);
            // Not by returning: the runtime then writes into memory of its own, which one of the calls may have unmapped (#229: a Call that named it
            // as something to send, and found nobody waiting).
            CurrentProcess.Exit(counts[StatusCount] == 0 ? 0 : 1);
            return 1;
        }

        // Never ThreadExit (3) or ProcessExit (73), which would end the run with whatever code their argument holds, nor
        // ThreadStart, which would run a thread at a random address in this process.
        private static ulong PickNumber()
        {
            var number = PickAnyNumber();
            return number is (ulong)SyscallNumber.ThreadExit or (ulong)SyscallNumber.ThreadStart or (ulong)SyscallNumber.ProcessExit ? 0 : number;
        }

        private static ulong PickAnyNumber()
        {
            var r = Next();
            return (r & 15) switch
            {
                < 10 => s_calls[(int)((r >> 8) % (ulong)s_calls.Length)],
                10 or 11 => (r >> 8) % 128,
                12 => Next(),
                13 => 0x8000_0000_0000_0000 | Next(),
                14 => (ulong)SyscallNumber.Count + (r >> 8) % 1000,
                _ => 0,
            };
        }

        private static ulong PickArgument(byte* scratch)
        {
            var r = Next();
            return (r & 15) switch
            {
                0 or 1 => Next(),
                2 => 0,
                3 => (r >> 8) % 4096,
                4 => 0xFFFF_FFFF_8000_0000 + (r >> 8) % 0x1000_0000,
                5 => 0xFFFF_8000_0000_0000 | (r >> 8),
                6 => (1UL << 47) - (r >> 8) % 4096,
                7 => (1UL << 48) - (r >> 8) % 4096,
                8 => (1UL << 38) - (r >> 8) % 4096,
                9 or 10 => (ulong)scratch + (r >> 8) % 1024,
                11 => (ulong)scratch - (r >> 8) % 65536,
                12 => (r >> 8) % 1100,
                13 => 511 + (r >> 8) % 3,
                14 => 0x8000_0000_0000_0000 | (r >> 8),
                _ => 64 * 1024 + (r >> 8) % 4096,
            };
        }

        // A single-threaded fuzzer must not wait for a partner it will never have: on an endpoint or notification it made
        // itself, a Recv or NotifyWait would block for ever. The calls that can wait are made non-blocking (#36), and a
        // FutexWait gets a timeout of at most a millisecond (#41): every other bit of their arguments stays random. The
        // kernel refuses ThreadSuspend on the calling thread, so that cannot stop it either.
        private static void NeverWait(ulong* registers)
        {
            switch ((SyscallNumber)registers[0])
            {
                case SyscallNumber.Send:
                case SyscallNumber.Call:
                case SyscallNumber.Recv:
                case SyscallNumber.ReplyRecv:
                    registers[2] |= MessageInfo.NonBlocking;
                    break;
                case SyscallNumber.NotifyWait:
                    registers[2] = 1;
                    break;
                case SyscallNumber.FutexWait:
                    registers[3] = 1 + registers[3] % FutexTimeout;
                    break;
            }
        }

        // xorshift64* (Vigna): fast and plenty for choosing cases.
        private static ulong Next()
        {
            s_state ^= s_state >> 12;
            s_state ^= s_state << 25;
            s_state ^= s_state >> 27;
            return s_state * 0x2545_F491_4F6C_DD1D;
        }

        private static ulong ReadNumber(ref int position)
        {
            while (position < Arguments.Length && Arguments.At(position) == ' ')
                position++;
            ulong value = 0;
            while (position < Arguments.Length && Arguments.At(position) >= '0' && Arguments.At(position) <= '9')
                value = value * 10 + (ulong)(Arguments.At(position++) - '0');
            return value;
        }

        // "fuzz: seed <s>, <n> calls, ok <a>, invalid-syscall <b>, not-implemented <c>, invalid-argument <d>,
        // invalid-address <e>, invalid-handle <f>, other defined <g>, other <h>"
        private static void Report(ulong seed, ulong calls, ulong* counts)
        {
            var line = stackalloc byte[320];
            var length = 0;
            Append(line, ref length, "fuzz: seed ");
            Append(line, ref length, seed);
            Append(line, ref length, ", ");
            Append(line, ref length, calls);
            Append(line, ref length, " calls, ok ");
            Append(line, ref length, counts[0]);
            Append(line, ref length, ", invalid-syscall ");
            Append(line, ref length, counts[1]);
            Append(line, ref length, ", not-implemented ");
            Append(line, ref length, counts[2]);
            Append(line, ref length, ", invalid-argument ");
            Append(line, ref length, counts[3]);
            Append(line, ref length, ", invalid-address ");
            Append(line, ref length, counts[4]);
            Append(line, ref length, ", invalid-handle ");
            Append(line, ref length, counts[5]);
            Append(line, ref length, ", other defined ");
            ulong rest = 0;
            for (var i = 6; i < (int)StatusCount; i++)
                rest += counts[i];
            Append(line, ref length, rest);
            Append(line, ref length, ", other ");
            Append(line, ref length, counts[StatusCount]);
            Debug.Print(line, length);
        }

        private static void Append(byte* line, ref int length, string text)
        {
            for (var i = 0; i < text.Length; i++)
                line[length++] = (byte)text[i];
        }

        private static void Append(byte* line, ref int length, ulong value)
        {
            var digits = stackalloc byte[20];
            var count = 0;
            do
            {
                digits[count++] = (byte)('0' + value % 10);
                value /= 10;
            }
            while (value != 0);
            while (count > 0)
                line[length++] = digits[--count];
        }
    }
}
