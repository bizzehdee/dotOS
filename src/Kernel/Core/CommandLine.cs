using DotKernel.Hal.Limine;

namespace DotKernel.Core
{
    // The kernel command line Limine reports: space-separated tokens of printable ASCII.
    internal static unsafe class CommandLine
    {
        // Whether `token` appears as a whole space-separated token. False when Limine gave no command line.
        public static bool HasToken(ExecutableCmdlineResponse* response, string token)
        {
            if (response == null || response->Cmdline == null)
                return false;

            var text = response->Cmdline;
            var start = 0;
            for (var i = 0; ; i++)
            {
                var end = text[i] == 0;
                if (end || text[i] == (byte)' ')
                {
                    if (Matches(text + start, i - start, token))
                        return true;
                    if (end)
                        return false;
                    start = i + 1;
                }
            }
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
    }
}
