using DotKernel.Core.Debug;
using DotKernel.Hal.Limine;

namespace DotKernel.Core
{
    // The kernel command line Limine reports: space-separated tokens of printable ASCII. Limine's copy
    // is in bootloader-reclaimable memory, which the frame allocator takes back once the kernel runs on
    // its own page tables (M2 #13), so it is copied into the kernel at the start of boot, and every
    // reader uses the copy.
    internal static unsafe class CommandLine
    {
        public const int MaxLength = 1024;

        private static Text s_text;
        private static int s_length;

        public static bool Truncated { get; private set; }

        // Called once, first thing in kmain. No command line leaves the copy empty.
        public static void Capture(ExecutableCmdlineResponse* response)
        {
            s_length = 0;
            Truncated = false;
            if (response == null || response->Cmdline == null)
                return;

            var source = response->Cmdline;
            fixed (Text* text = &s_text)
            {
                while (source[s_length] != 0)
                {
                    if (s_length == MaxLength)
                    {
                        Truncated = true;
                        return;
                    }

                    text->Bytes[s_length] = source[s_length];
                    s_length++;
                }
            }
        }

        // "command line: cut at 1024 bytes" when it was too long to keep whole.
        public static void WriteWarning()
        {
            if (!Truncated)
                return;
            KernelLog.Write("command line: cut at ");
            KernelLog.WriteDecimal(MaxLength);
            KernelLog.WriteLine(" bytes");
        }

        // Whether `token` appears as a whole space-separated token.
        public static bool HasToken(string token)
        {
            fixed (Text* text = &s_text)
            {
                var start = 0;
                for (var i = 0; i <= s_length; i++)
                {
                    if (i == s_length || text->Bytes[i] == (byte)' ')
                    {
                        if (Matches(text->Bytes + start, i - start, token))
                            return true;
                        start = i + 1;
                    }
                }
            }

            return false;
        }

        private static bool Matches(byte* candidate, int length, string token)
        {
            if (length != token.Length)
                return false;

            for (var i = 0; i < length; i++)
            {
                if (candidate[i] != token[i])
                    return false;
            }

            return true;
        }

        private struct Text
        {
            public fixed byte Bytes[MaxLength];
        }
    }
}
